using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Threading;
using VideoEngine;

namespace Studio;

public sealed class SourceRateOption : System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    public string Label { get; private set; } = "原片码率";
    public override string ToString() => Label;
    public void Update(string text)
    {
        if (Label == text) return;
        Label = text;
        PropertyChanged?.Invoke(this,new(nameof(Label)));
    }
}

public partial class MainWindow
{
    readonly SourceRateOption sourceRateOption = new();
    static readonly int[] targets = [0, 90, 70, 50, 30];
    readonly DispatcherTimer addedTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    int SelectedQuality => QualityId == AutoQuality ? 22 : QualityPresets.Levels[QualityId];
    bool UseSourceRate => QualityId == AutoQuality && Fast.IsChecked != true &&
        TargetPercent == 0 && string.IsNullOrWhiteSpace(Bitrate.Text);
    static string SourceRateLabel(Asset asset) =>
        $"原片视频码率{(asset.Source.Video.Kbps > 0 ? "" : "约")} {Processor.SourceKbps(asset.Source,asset.Bytes)} kbps";
    int TargetPercent => Fast.IsChecked != true && SizeTarget.SelectedIndex > 0
        ? targets[SizeTarget.SelectedIndex] : 0;

    void SetupOutputFeedback()
    {
        Init(SizeTarget, targets.Select(n => n == 0 ? "不限制" : $"压缩至原片的 {n}%").ToArray());
        SizeTarget.SelectedIndex = 0;
        Format.SelectionChanged += (_,_) => { if (!applyingPage) CopyFormat.SelectedIndex=Format.SelectedIndex; };
        CopyFormat.SelectionChanged += (_,_) => { if (!applyingPage) Format.SelectedIndex=CopyFormat.SelectedIndex; };
        foreach (var selector in new Selector[] { SizeTarget, Quality, Format, CopyFormat, Codec })
            selector.SelectionChanged += (_, _) => UpdateRateHint();
        foreach (var field in new[] { Bitrate, Start, End, Extra, EndClip, Crop, External })
            field.TextChanged += (_, _) => UpdateRateHint();
        Sizes.AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler((_, _) => UpdateRateHint()));
        foreach (var panel in new Panel[] { AudioTracks, SubTracks })
        {
            panel.AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler((_, _) => UpdateRateHint()));
            panel.AddHandler(ToggleButton.UncheckedEvent, new RoutedEventHandler((_, _) => UpdateRateHint()));
        }
        Burn.Checked += (_, _) => UpdateRateHint();
        Burn.Unchecked += (_, _) => UpdateRateHint();
        Encrypt.Checked += (_, _) => UpdateRateHint();
        Encrypt.Unchecked += (_, _) => UpdateRateHint();
        assets.CollectionChanged += (_, _) => UpdateRateHint();
        // Selection changes can temporarily clear a combo or a radio group. Compare once after the edit.
        bool scheduled = false;
        void Edited(object sender, RoutedEventArgs e)
        {
            if (scheduled || applyingPage || closing) return;
            scheduled = true;
            Dispatcher.InvokeAsync(() =>
            {
                scheduled = false;
                RefreshApplyAction();
            }, DispatcherPriority.DataBind);
        }
        foreach (var panel in new UIElement[] { Options, CaptionPanel })
        {
            panel.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler(Edited), true);
            panel.AddHandler(Selector.SelectionChangedEvent, new SelectionChangedEventHandler(Edited), true);
            panel.AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler(Edited), true);
            panel.AddHandler(ToggleButton.UncheckedEvent, new RoutedEventHandler(Edited), true);
        }
        Tasks.SelectionChanged += (_, _) => UpdateSelection();
        addedTimer.Tick += (_, _) => ClearAdded();
        RefreshQueueBadge();
    }

    void DisableCopyClick(object sender, RoutedEventArgs e)
    {
        Fast.IsChecked = false;
        RefreshOptions();
    }

    void UpdateCopyStatus()
    {
        if (applyingPage) return;
        if (editingCaptions)
        {
            ShowIt(Fast, false);
            ShowIt(CopyStatus, false);
            ShowIt(DisableCopy, false);
            UpdateSubmitActions();
            return;
        }
        bool hls = IsHls;

        string message = "";
        bool available = !hls;
        if (hls)
        {
            var inputs = EditorInputs();
            if (importsActive > 0) message = "正在检测素材…";
            else if (assets.Count == 0) message = "添加视频后自动检测是否支持原画直切。";
            else if (inputs.Count == 0) message = "请在素材列表中选中要切片的视频。";
            else if (Burn.IsChecked == true) message = "直切无法烧录字幕，请取消字幕烧录。";
            else if (SelectedSlice == Slice.HlsTs && Encrypt.IsChecked == true &&
                     (SubRule.SelectedIndex > 0 || External.Text.Length > 0))
                message = "加密 HLS 请烧录字幕或关闭字幕，避免生成明文字幕。";
            else
            {
                try
                {
                    string rule = Rule(true);
                    int supported = 0;
                    string? problem = null;
                    foreach (var item in inputs)
                    {
                        Processor.CheckSubtitles(item.Source, Rule(false), External.Text.Length>0, false, "hls");
                        var reason = Processor.HlsCopyIssue(item.Source, rule, false, SelectedSlice);
                        if (reason == null) supported++;
                        else if (problem == null || ReferenceEquals(item, Files.SelectedItem))
                            problem = inputs.Count == 1 ? reason : $"{item.Name} · {reason}";
                    }
                    available = supported == inputs.Count;
                    message = inputs.Count == 1 ? problem ?? "当前视频支持原画直切。"
                        : $"共 {inputs.Count} 个视频，{supported} 个支持原画直切。"
                          + (available ? "" : $"\n{problem}");
                    if (available && SelectedSlice == Slice.HlsTs &&
                        inputs.Any(item => Processor.NeedsTsAudioConversion(item.Source, rule)))
                        message = "检测到特殊声道配置。直切保留原视频，仅将特殊音轨转为标准 AAC，保留声道数。";
                }
                catch (ArgumentException ex) { message = ex.Message; }
            }
        }
        else
        {
            var inputs=EditorInputs();
            available=false;
            if (mode!=Mode.Compose && importsActive==0 && inputs.Count>0 && Format.SelectedIndex>=0 && AudioRule.SelectedIndex>=0)
            {
                try
                {
                    string audio=Rule(true), format=formats[Format.SelectedIndex];
                    if (Burn.IsChecked==true || (mode==Mode.Trim && Crop.Text.Length>0))
                        message="烧录字幕或裁剪画面需要转码。";
                    else if (mode==Mode.Trim && External.Text.Length>0 && TrimTime(Start.Text)>0)
                        message="带外挂字幕从中间裁剪时需要转码。";
                    else if ((mode==Mode.Split || format=="ts") && (SubRule.SelectedIndex>0 || External.Text.Length>0))
                        message="当前字幕设置不支持无损复制。";
                    else
                    {
                        foreach (var item in inputs)
                            Processor.CheckSubtitles(item.Source, Rule(false), External.Text.Length>0, false, format);
                        available=true;
                        foreach (var item in inputs)
                        {
                            if (!item.CopyResults.TryGetValue((format,audio),out var reason))
                            {
                                available=false;
                                if (!probingCopy) _=ProbeCopyAsync(item,format,audio);
                                message="正在检查无损复制…";
                                break;
                            }
                            if (reason.Length==0) continue;
                            available=false;
                            message=inputs.Count==1 ? reason : $"{item.Name} · {reason}";
                            break;
                        }
                    }
                }
                catch (ArgumentException ex) { message=ex.Message; }
            }
            if (inputs.Count==0 && Fast.IsChecked==true && importsActive==0 && assets.Count==0)
            {
                Fast.IsChecked=false;
                ShowIt(EncodeBox,true);
                ShowIt(CopyBox,false);
            }
        }
        ShowIt(Fast, available);
        DisableCopy.Content=hls ? "关闭直切，改用转码" : "改用转码";
        ShowIt(CopyStatus, hls || message.Length > 0);
        CopyStatus.Text = message;
        Fast.IsEnabled = available;
        if (!probingCopy && importsActive == 0 && mode != Mode.Compose)
        {
            // Validate off-screen copy settings too, one FFmpeg probe at a time.
            foreach (var item in assets)
            {
                if (!item.Included || item == previewAsset) continue;
                var saved = EditorOptions(item);
                if (!saved.Fast || mode == Mode.Split && saved.SliceType == 0) continue;
                if (saved.Audio == 5 && saved.AudioIds.Length == 0) continue;
                string audio = TrackRule(true, saved.Audio, saved.AudioIds);
                string format = formats[saved.CopyFormat];
                if (item.CopyResults.ContainsKey((format, audio))) continue;
                _ = ProbeCopyAsync(item, format, audio);
                break;
            }
        }
        UpdateSubmitActions();
        // Keep an explicit copy request intact until the user opts into encoding.
        ShowIt(DisableCopy, !available && Fast.IsChecked == true && importsActive == 0 && (!hls || Files.SelectedItems.Count > 0));
    }

    bool probingCopy;
    async Task ProbeCopyAsync(Asset asset,string format,string audio)
    {
        probingCopy=true;
        try
        {
            await Task.Yield();
            await ReadCopyIssue(asset,format,audio);
        }
        finally { probingCopy=false; }
        if (!lifetime.IsCancellationRequested) UpdateCopyStatus();
    }

    async Task<string> ReadCopyIssue(Asset asset, string format, string audio)
    {
        if (asset.CopyResults.TryGetValue((format,audio),out var cached)) return cached;
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        string result="";
        try { await Processor.ProbeCopy(asset.Source,audio,format,timeout.Token); }
        catch (ArgumentException ex) { result=ex.Message; }
        catch (OperationCanceledException) { result="检测无损复制超时，请重新导入素材。"; }
        catch (Exception ex) when (ex is System.IO.IOException or System.IO.InvalidDataException or System.ComponentModel.Win32Exception) { result=$"无法确认音视频可无损封装为 {format.ToUpperInvariant()}，请转码或更换封装格式。"; }
        return asset.CopyResults[(format,audio)] = result;
    }

    bool checkingCopies;

    // A shared copy request can target videos whose own settings never needed a remux probe.
    async Task<bool> CheckPendingCopies(IReadOnlyList<Asset> inputs, List<Job> pending)
    {
        if (!pending.Any(j => j.Fast)) return true;
        int page = Nav.SelectedIndex;
        var source = previewAsset;
        string output = Output.Text;
        object Key(Asset asset) => BatchKey(CurrentOptions(asset));
        var selection = JobInputs(); // Application checks the source first, even when it is not row one.
        var settings = inputs.Select(Key).ToArray();
        checkingCopies = true;
        UpdateSubmitActions();
        try
        {
            for (int i = 0; i < pending.Count; i++)
            {
                var job = pending[i];
                if (!job.Fast || job.Mode == Mode.Split && job.Slice is Slice.HlsTs or Slice.HlsMp4) continue;
                var asset = inputs[i];
                var issue = await ReadCopyIssue(asset, job.Format, job.Audio);
                if (closing || lifetime.IsCancellationRequested) return false;
                if (importsActive != 0 || Nav.SelectedIndex != page || previewAsset != source ||
                    Output.Text != output || !selection.SequenceEqual(assets.Where(a => a.Included)))
                {
                    Status.Text = "素材或输出设置已变化，请重新操作。";
                    return false;
                }
                if (issue.Length > 0)
                {
                    Status.Text = RateHint.Text = $"{asset.Name} · {issue}";
                    return false;
                }
            }
            if (settings.SequenceEqual(inputs.Select(Key))) return true;
            Status.Text = "视频参数已变化，请重新操作。";
            return false;
        }
        finally
        {
            checkingCopies = false;
            if (!closing) UpdateSubmitActions();
        }
    }

    void UpdateSubmitActions()
    {
        bool empty = checkingCopies || importsActive > 0 || !assets.Any(a => a.Included);
        ApplyParameters.IsEnabled = !empty && previewAsset?.Included == true && ApplyParameters.Visibility == Visibility.Visible;
        AddCaptions.IsEnabled = StartCaptions.IsEnabled = !empty;
        bool blocked = empty || (previewAsset?.Included == true && Fast.IsChecked == true && !Fast.IsEnabled);
        AddQueueButton.IsEnabled = !blocked;
        StartButton.IsEnabled = !blocked;
        StartButton.ToolTip = StartCaptions.ToolTip = running ? "当前任务完成后，按队列顺序处理。" : null;
    }

    bool updatingHeights;
    RadioButton? referenceSize;

    void SelectHeight(int height)
    {
        // A batch reference may have a height outside the standard presets.
        var choice = Resolutions.SingleOrDefault(c => (int)c.Tag == height);
        if (referenceSize != null && choice != referenceSize)
        {
            Sizes.Children.Remove(referenceSize);
            referenceSize = null;
        }
        if (choice == null)
        {
            choice = referenceSize = new RadioButton { Tag = height, Content = $"{height}p" };
            int index = 1 + Resolutions.Count(c => (int)c.Tag > height);
            Sizes.Children.Insert(index, choice);
        }
        choice.IsChecked = true;
    }

    void UpdateHeightChoices()
    {
        var inputs = EditorInputs();
        int limit = int.MaxValue;
        var layout = (Layout)LayoutMode.SelectedIndex;
        var original = Resolutions.First();
        var dimensions = new HashSet<string>();
        string? current = null;
        if (inputs.Count > 0 && mode == Mode.Compose && layout is Layout.Join or Layout.Horizontal or Layout.Vertical or Layout.Grid)
        {
            var size = Processor.CompositeSize(inputs.Select(a => a.Source.Video), layout);
            limit = size.Height;
            dimensions.Add($"{size.Width}×{size.Height}");
        }
        else foreach (var asset in inputs)
        {
            try
            {
                var video = asset.Source.Video;
                var area = mode == Mode.Trim ? CropArea.Parse(Crop.Text, video) : CropArea.Full(video);
                limit = Math.Min(limit, area.Height);
                string size = $"{area.Width}×{area.Height}";
                dimensions.Add(size);
                if (ReferenceEquals(asset, Files.SelectedItem)) current = size;
            }
            catch (ArgumentException)
            {
                original.Content = "原始";
                original.ToolTip = null;
                ShowIt(OriginalSizesHint, false);
                return; // Incomplete coordinates are validated before enqueue.
            }
        }
        if (dimensions.Count == 1) current = dimensions.First();
        // Other checked videos have independent crops and must not cap the current editor.
        if (!Grouped && previewAsset?.Included == true)
        {
            foreach (var a in JobInputs())
            {
                if (ReferenceEquals(a,previewAsset)) continue;
                var video = a.Source.Video;
                try
                {
                    var area = mode == Mode.Trim ? CropArea.Parse(EditorOptions(a).Crop,video) : CropArea.Full(video);
                    dimensions.Add($"{area.Width}×{area.Height}");
                }
                catch (ArgumentException) { /* Incomplete edits are reported on submission. */ }
            }
        }
        original.Content = current == null ? "原始" : $"原始({current})";
        bool mixed = dimensions.Count > 1;
        original.ToolTip = mixed ? string.Join("、", dimensions) : null;
        ShowIt(OriginalSizesHint, mixed);
        OriginalSizesHint.Text = mixed
            ? "各片原始尺寸：" + string.Join("、", dimensions.Take(3)) +
              (dimensions.Count > 3 ? $" 等 {dimensions.Count} 种" : "")
            : "";
        OriginalSizesHint.ToolTip = original.ToolTip;
        ApplyHeightLimit(limit);
    }

    void ApplyHeightLimit(int limit)
    {
        updatingHeights = true;
        try
        {
            if (SelectedHeight >= limit) Resolutions.First().IsChecked = true;
            int index = 0;
            foreach (var box in Resolutions)
            {
                int height = (int)box.Tag;
                // The original option already covers the full output height.
                bool allowed = height == 0 || height < limit;
                ShowIt(box, allowed);
                if (allowed)
                {
                    Grid.SetColumn(box, index % 3);
                    Grid.SetRow(box, index / 3);
                    index++;
                }
            }
        }
        finally { updatingHeights = false; }
    }

    void UpdateRateHint()
    {
        if (updatingHeights || applyingPage) return;
        UpdateHeightChoices();
        UpdateCopyStatus();
        if (mode != Mode.Compose || LayoutMode.SelectedIndex != (int)Layout.Intro || clipPaths != (Extra.Text, EndClip.Text))
        {
            clipProbe?.Cancel();
            clipPaths = null;
            clips = null;
        }
        SizeTarget.ToolTip = mode switch
        {
            Mode.Split => "每个原片按全部分片合计，HLS 共用音轨只计一次。",
            Mode.Trim => "按保留时长折算原片大小，再按比例估算输出大小。",
            Mode.Compose => "拼接按各段合计，多画面按首个视频和最短时长，其他按主视频估算。",
            _ => "按每份原片单独估算输出大小。"
        };
        bool hls = IsHls;
        int percent = TargetPercent;
        bool manual = percent == 0 && !string.IsNullOrWhiteSpace(Bitrate.Text);
        Bitrate.IsEnabled = percent == 0;
        Quality.IsEnabled = percent == 0 && !manual;
        var asset = Files.SelectedItem as Asset;
        bool group = mode == Mode.Compose && LayoutMode.SelectedIndex is 0 or 4 or 5 or 6;
        var reference = group ? JobInputs().FirstOrDefault() : asset;
        int selected = SelectedHeight;
        string autoRate = "自动识别";
        string label = "原片码率";
        try
        {
            if (reference != null)
            {
                int kbps = Processor.SourceKbps(reference.Source,reference.Bytes);
                int basis = selected > 0 ? selected : reference.Source.Video.Height;
                autoRate = (reference.Source.Video.Kbps > 0 ? "" : "约") + kbps;
                label = $"原片码率 · {QualityPresets.ReferenceLevel(basis,kbps)}";
            }
        }
        catch (ArgumentException) { label = "原片码率 · 未知"; autoRate = "无法识别"; }
        sourceRateOption.Update(label);
        Quality.ToolTip = UseSourceRate && reference != null ?
            "数字为近似画质档位，按相同分辨率的预设码率估算，仅供参考。实际按码率编码。" : null;
        int height = selected == 0 ? asset?.Source.Video.Height ?? 0 : selected;
        BitrateExample.Text = UseSourceRate ? autoRate :
            height == 0 ? "留空使用预设" : $"例如 {Processor.ExampleKbps(height, SelectedQuality)}";
        ShowIt(BitrateExample, Bitrate.Text.Length == 0 && percent == 0);
        Bitrate.ToolTip = percent > 0 ? "已按输出文件大小计算码率。" :
            "留空使用画质预设。手动填写时只输入数字。";
        System.Windows.Automation.AutomationProperties.SetHelpText(Bitrate, $"{BitrateExample.Text}。{Bitrate.ToolTip}");
        ShowIt(RateHint, mode == Mode.Split || Fast.IsChecked != true);
        if (mode == Mode.Split)
        {
            if (asset == null) { RateHint.Text = "请在素材列表中选中要切片的视频。"; return; }
            try { RateHint.Text = SplitHint(asset, hls, percent, manual); }
            catch (ArgumentException ex) { RateHint.Text = ex.Message; }
            return;
        }
        string AudioSelection() => mode == Mode.Compose && LayoutMode.SelectedIndex == (int)Layout.Audio ? "" : Rule(true);
        string prefix = asset == null ? "" : $"原片 {asset.Source.Video.Codec.ToUpperInvariant()} · {asset.Bytes / 1048576d:F1} MB";
        if (percent > 0)
        {
            RateHint.Text = (string)SizeTarget.ToolTip;
            if (asset == null || Format.SelectedIndex < 0) return;
            try
            {
                var estimate = Estimate(asset, AudioSelection());
                int rate = estimate.Rate(percent, formats[Format.SelectedIndex]);
                if (mode != Mode.Encode) prefix = $"预计 {estimate.Seconds:0.##} 秒";
                RateHint.Text = $"{prefix} → 约 {estimate.Bytes / 1048576d * percent / 100:F1} MB\n视频 {rate} kbps · 实际大小可能有偏差";
            }
            catch (ArgumentException ex) { RateHint.Text = ex.Message; }
            return;
        }
        if (manual)
        {
            RateHint.Text = "指定码率优先，画质预设不生效。";
            if (!int.TryParse(Bitrate.Text, out int rate) || rate is < 1 or > 1000000)
                RateHint.Text = "请输入 1 到 1000000 的整数，或留空使用预设。";
            else if (asset != null)
            {
                try
                {
                    var estimate = Estimate(asset, AudioSelection());
                    if (mode != Mode.Encode) prefix = $"预计 {estimate.Seconds:0.##} 秒";
                    double mb = (rate + Processor.AudioKbps * estimate.Tracks)
                        * estimate.Seconds * 1000 / 8 / 1048576;
                    RateHint.Text = $"{prefix} → 约 {mb:F1} MB\n指定码率优先，画质预设不生效。";
                }
                catch (ArgumentException ex) { RateHint.Text = ex.Message; }
            }
            return;
        }
        if (UseSourceRate)
        {
            asset = reference;
            try
            {
                RateHint.Text = asset == null ? "添加视频后自动识别原片视频码率。" :
                    SourceRateLabel(asset) + (group ? "\n以首个视频为准。" : "\n每个素材单独识别，实际输出码率可能有偏差。");
            }
            catch (ArgumentException ex) { RateHint.Text = ex.Message; }
            return;
        }
        string info = SelectedQuality switch
        {
            18 => "高画质优先保留细节，文件可能比原片大。",
            20 => "介于高画质和标准之间，文件大小取决于画面和编码器。",
            22 => "标准兼顾画质和体积，降分辨率不保证变小。",
            25 => "均衡压缩比标准更省空间，比高压缩保留更多细节。",
            28 => "高压缩可减小体积，细节会有损失。",
            _ => "实际画质和体积取决于画面和编码器。"
        };
        RateHint.Text = (asset == null ? "" : prefix + " · ") + "预览为原片\n" + info;
    }

    string SplitHint(Asset? asset, bool hls, int percent, bool manual)
    {
        bool copy = Fast.IsChecked == true;
        int rate = 0;
        if (!copy && manual && (!int.TryParse(Bitrate.Text, out rate) || rate is < 1 or > 1000000))
            return "请输入 1 到 1000000 的整数，或留空使用预设。";
        string note = copy ? (hls ? "仅限 H.264 和 AAC-LC，按原片关键帧切分。" : "保留原画质，切点靠近关键帧。") :
            percent > 0 ? "按全部分片合计分配码率，实际大小可能有偏差。" :
            manual ? "使用指定码率，画质预设不生效。" :
            hls ? "按画质和分辨率分配码率，实际大小可能有偏差。" : "按画质预设粗估，实际大小取决于画面和编码器。";
        if (asset == null) return note + "\n添加素材后显示预计输出大小。";
        if (UseSourceRate)
        {
            rate = Processor.SourceKbps(asset.Source,asset.Bytes);
            note = SourceRateLabel(asset) + "，按此目标重新编码。";
        }
        string audio = Rule(true);
        if (copy && hls) Processor.CheckHlsCopy(asset.Source, audio, Burn.IsChecked == true, SelectedSlice);
        var plan = Processor.PlanSplit(asset.Source, asset.Bytes, SelectedSlice,
            formats[Math.Max(0, (copy ? CopyFormat : Format).SelectedIndex)], [copy ? 0 : SelectedHeight],
            audio, SelectedQuality, rate, percent, copy, false);
        string scope = assets.Count > 1 ? "当前素材" : "";
        var lines = new List<string> { $"{scope}预计输出大小 · 合计约 {plan.TotalMB:F1} MB" };
        foreach (var v in plan.Variants)
        {
            string label = v.Height == 0 ? "原始" : $"{v.Height}p";
            string approx = copy || !hls && percent == 0 && !manual && !UseSourceRate ? "约 " : "";
            lines.Add($"{label} · {approx}{v.Kbps} kbps · {v.MB:F1} MB");
        }
        if (plan.SharedAudioMB > 0) lines.Add($"共用音轨 · {plan.SharedAudioMB:F1} MB");
        lines.Add(note);
        return string.Join("\n", lines);
    }

    void SetPlaying(bool playing)
    {
        string text = playing ? "暂停" : "播放";
        if (Equals(PlayButton.Content, text)) return;
        PlayButton.Content = text;
        PlayButton.Tag = playing ? "\uE769" : "\uE768";
    }

    void UpdateSelection()
    {
        var selected = Tasks.SelectedItems.Cast<Entry>();
        int count = Tasks.SelectedItems.Count;
        int removable = selected.Count(item => item.State != "处理中");
        RemoveButton.IsEnabled = removable > 0;
        RemoveButton.ToolTip = "支持 Ctrl 多选、Shift 连选、Ctrl+A 全选。跳过处理中的任务，保留文件。";
        RetryButton.IsEnabled = selected.Any(CanRetry);
        OpenButton.IsEnabled = count == 1;
        ShowIt(SelectionHint, count > 1);
        SelectionHint.Text = $"已选 {count} 项" + (removable < count ? " · 跳过处理中的任务" : "");
    }

    void RefreshQueueBadge()
    {
        UpdateSubmitActions();
        int waiting = queue.Count(item => item.State == "等待中");
        QueueCount.Text = waiting > 99 ? "99+" : waiting.ToString();
        QueueBadge.ToolTip = $"{waiting} 项等待处理";
        ShowIt(QueueBadge, waiting > 0);
        ShowIt(EmptyQueue, queue.Count == 0);
        bool active = queue.Any(item => item.State == "处理中");
        int scheduled = 0;
        foreach (var entry in queue)
        {
            bool included = entry.State == "等待中" && InQueueScope(entry);
            if (included) scheduled++;
            entry.SetWaitingHint(!included || !(running || paused) ? "" : paused ? "已暂停" : "自动接续");
        }
        bool canContinue = scheduled > 0;
        if (!canContinue)
        {
            paused = false;
            if (!running) queueScope = null;
        }
        RunAllButton.IsEnabled = waiting > 0 && ((!running && !paused) || waiting > scheduled);
        RunAllButton.ToolTip = running || paused ? "将所有等待任务纳入当前队列，按顺序处理。" : null;
        CancelButton.IsEnabled = active;
        PauseButton.IsEnabled = canContinue && (paused || active);
        PauseButton.Content = paused ? "继续队列" : "暂停队列";
        PauseButton.Tag = paused ? "\uE768" : "\uE769";
        PauseButton.ToolTip = paused ? "继续处理等待任务" : "当前任务完成后暂停";
        PauseButton.SetResourceReference(StyleProperty, paused ? "BlueAction" : "PauseAction");
        int done = queue.Count(item => item.State == "已完成");
        ClearButton.IsEnabled = done > 0;
        ClearQueueButton.IsEnabled = queue.Count > 0 && !running && !active;
        ClearQueueButton.ToolTip = running || active ? "请先暂停队列并等待当前任务结束" : "清空所有任务记录，保留原视频和输出文件";
        UpdateSelection();
        if (queue.Count == 0) { QueueHint.Text = "队列为空"; return; }
        QueueHint.Inlines.Clear();
        void AddCount(string text, string color)
        {
            var count = new TextBlock { Text = text, Margin = new Thickness(0, 0, 12, 0) };
            count.SetResourceReference(TextBlock.ForegroundProperty, color);
            QueueHint.Inlines.Add(new InlineUIContainer(count));
        }
        if (paused) AddCount(active ? "当前任务完成后暂停" : "已暂停", "AmberInk");
        if (active) AddCount("处理中 1 项", "BlueInk");
        int failed = queue.Count(x => x.State == "失败");
        int canceled = queue.Count(x => x.State == "已取消");
        AddCount($"等待 {waiting} 项", "Sub");
        AddCount($"完成 {done} 项", done > 0 ? "DoneInk" : "Sub");
        AddCount($"失败 {failed} 项", failed > 0 ? "RedInk" : "Sub");
        if (canceled > 0) AddCount($"已取消 {canceled} 项", "Sub");
    }

    void ShowQueueNotice(string notice)
    {
        addedTimer.Stop();
        QueueNotice.Text = notice;
        ShowIt(QueueNotice, notice.Length > 0);
        addedTimer.Start();
    }

    void ConfirmAdded(int count, string notice = "")
    {
        ShowQueueNotice(notice);
        AddQueueButton.Content = count == 0 ? "已在队列中" : $"已加入 {count} 项";
        AddQueueButton.SetResourceReference(Control.BackgroundProperty, "AddedSoft");
        AddQueueButton.SetResourceReference(Control.ForegroundProperty, "AddedInk");
        AddQueueButton.Tag = "\uE73E";
    }

    void ClearAdded()
    {
        addedTimer.Stop();
        ShowIt(QueueNotice, false);
        AddQueueButton.Content = "加入队列";
        AddQueueButton.ClearValue(Control.BackgroundProperty);
        AddQueueButton.ClearValue(Control.ForegroundProperty);
        AddQueueButton.Tag = "\uE710";
    }
}
