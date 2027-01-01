using Microsoft.Win32;
using System.IO;
using System.Windows;
using VideoEngine;

namespace Studio;

public partial class MainWindow
{
    static readonly string[] Languages = Processor.Languages.Keys.ToArray();
    static readonly string[] SubtitleExtensions = [".srt", ".ass", ".ssa", ".vtt"];
    static readonly string SubtitleFilter = "字幕|" + string.Join(";", SubtitleExtensions.Select(ext => "*" + ext));
    volatile int subtitleRevision;
    // Keep only explicit choices. Automatic matches must be checked again at submission.
    readonly Dictionary<Asset, string> burnFiles = new(ReferenceEqualityComparer.Instance);
    bool BurningExisting => editingCaptions && ExistingMode.IsChecked == true;
    readonly HashSet<(bool Translation,long Bytes)> declinedModels = [];

    void SetupCaptions()
    {
        assets.CollectionChanged += (_, e) =>
        {
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset) burnFiles.Clear();
            else if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Remove)
                foreach (Asset removed in e.OldItems!) burnFiles.Remove(removed);
        };
        Init(Spoken, ["自动识别", .. Processor.Languages.Values]);
        Init(TranslateTo, Languages.Select(Processor.TargetName).ToArray());
        Init(CaptionContent, "译文", "双语 · 译文在上", "仅原文");
        Init(CaptionFormat, "外挂字幕 · SRT", "可开关字幕 · 仅 MKV", "烧录到画面 · 仅视频");
        CaptionFormat.SelectionChanged += (_, _) => RefreshCaptionOutput();
        GenerateMode.Checked += (_, _) => SwitchCaptionMode();
        ExistingMode.Checked += (_, _) => SwitchCaptionMode();
        RefreshCaptionOutput();
        Init(SpeechTrack, "第 1 条音轨");
        Init(RecognitionModel, "快速 · Whisper Turbo", "高精度 · Whisper large-v2", "智能融合 · 双模型");
        foreach (var box in new[]{Spoken, TranslateTo, CaptionContent, RecognitionModel})
            box.SelectionChanged += (_, _) => RefreshModelInfo();
        DetectSpeech.Checked += (_, _) => RefreshModelInfo();
        DetectSpeech.Unchecked += (_, _) => RefreshModelInfo();
        JapaneseModel.Checked += (_, _) => RefreshModelInfo();
        JapaneseModel.Unchecked += (_, _) => RefreshModelInfo();
        processor.ConfirmModelDownload = (translation, bytes) => Dispatcher.InvokeAsync(() =>
        {
            if (closing || declinedModels.Contains((translation,bytes))) return false;
            string name = translation ? "翻译" : "识别";
            var dialog = new PromptDialog($"下载本地{name}模型？",
                $"本次需要下载约 {bytes/1048576d:N0} MB 的{name}组件。下载后可离线使用，视频、音频和字幕都留在本机。",
                "下载", "\uE896", false) { Owner = this };
            if (dialog.ShowDialog() == true) return true;
            declinedModels.Add((translation,bytes));
            return false;
        }).Task;
    }

    CaptionOptions CaptionSettings() => new(Spoken.SelectedIndex == 0 ? "auto" : Languages[Spoken.SelectedIndex-1],
        (CaptionText)CaptionContent.SelectedIndex,
        (CaptionOutput)CaptionFormat.SelectedIndex, Audio: SpeechTrack.SelectedIndex,
        Target: Languages[TranslateTo.SelectedIndex], DetectSpeech: DetectSpeech.IsChecked == true,
        JapaneseModel: JapaneseModel.IsChecked == true, Recognition: (SpeechModel)RecognitionModel.SelectedIndex);

    void SwitchCaptionMode()
    {
        RefreshCaptionOutput();
        if (!BurningExisting) RefreshCaptions();
        UpdateAssetActions();
        UpdateRateHint();
        CaptionScroll.ScrollToTop();
    }

    static (string? Path, string? Error) MatchSubtitle(string video, string? manual)
    {
        try
        {
            string? path = manual;
            if (manual == null)
            {
                foreach (var ext in SubtitleExtensions)
                {
                    var candidate = Path.ChangeExtension(video, ext);
                    if (!File.Exists(candidate)) continue;
                    if (path != null) return (null, "有多个同名字幕，请手动选择字幕。");
                    path = candidate;
                }
                if (path == null) return (null, "未找到同名字幕，请选择字幕文件。");
            }
            if (!File.Exists(path) || new FileInfo(path).Length == 0)
                return (null, "字幕文件不存在或为空，请重新选择。");
            return (path, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (null, "无法读取字幕文件，请检查文件和访问权限。");
        }
    }

    async Task<Dictionary<Asset, string>?> RefreshSubtitleFile()
    {
        int revision = ++subtitleRevision;
        if (!BurningExisting || Nav.SelectedIndex != CaptionTab) return null;
        var selected = Files.SelectedItems.Cast<Asset>().Select(a => (Asset: a, Manual: burnFiles.GetValueOrDefault(a))).ToArray();
        ChooseSubtitle.IsEnabled = selected.Length == 1;
        SubtitleName.ToolTip = null;
        SubtitleScope.ToolTip = null;
        SubtitleName.Text = selected.Length == 0 ? "请先选择视频" : "正在匹配同名字幕…";
        SubtitleScope.Text = "自动匹配视频同目录下的同名字幕。";
        if (selected.Length == 0 || importsActive > 0) return null;

        // Keep network and removable drive lookups off the UI thread. Discard obsolete selections.
        var matches = new Dictionary<Asset, string>(ReferenceEqualityComparer.Instance);
        string? problem = null, problemPath = null;
        await Task.Run(() =>
        {
            foreach (var (asset, manual) in selected)
            {
                if (revision != subtitleRevision) return;
                var (path, error) = MatchSubtitle(asset.Path, manual);
                if (path != null) matches.Add(asset, path);
                else if (problem == null)
                {
                    problem = $"「{asset.Name}」{error}";
                    problemPath = asset.Path;
                }
            }
        });
        if (revision != subtitleRevision || closing || importsActive > 0 || !BurningExisting || Nav.SelectedIndex != CaptionTab)
            return null;
        if (selected.Length == 1)
        {
            var path = matches.GetValueOrDefault(selected[0].Asset);
            SubtitleName.Text = path == null ? "待选择字幕" : Path.GetFileName(path);
            SubtitleName.ToolTip = path;
            SubtitleScope.Text = problem ?? (selected[0].Manual == null ? "已自动匹配同名字幕，可手动更换。" : "使用手动选择的字幕。");
        }
        else
        {
            SubtitleName.Text = $"已配字幕 {matches.Count} / {selected.Length} 项";
            SubtitleScope.Text = problem == null ? "仅烧录选中的视频，手动选择的字幕优先。" :
                problem + "单选该视频即可指定字幕。";
        }
        SubtitleScope.ToolTip = problemPath;
        return problem == null ? matches : null;
    }

    void PickSubtitle(object sender, RoutedEventArgs e)
    {
        if (previewAsset == null || Files.SelectedItems.Count != 1) return;
        var dialog = new OpenFileDialog { Filter = SubtitleFilter, InitialDirectory = Path.GetDirectoryName(previewAsset.Path) };
        if (dialog.ShowDialog(this) == true) UseSubtitle(dialog.FileName);
    }

    void UseSubtitle(string path)
    {
        if (previewAsset == null) return;
        if (!SubtitleExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
        {
            Error(new ArgumentException("请选择 SRT、ASS、SSA 或 VTT 字幕文件。"));
            return;
        }
        burnFiles[previewAsset] = path;
        Status.Text = "已选择字幕  ·  " + Path.GetFileName(path);
        _ = RefreshSubtitleFile();
    }

    void RefreshCaptionOutput()
    {
        var mode = (CaptionOutput)CaptionFormat.SelectedIndex;
        ShowIt(ExistingPanel, BurningExisting);
        ShowIt(RecognitionPanel, !BurningExisting);
        ShowIt(CaptionModelsPanel, !BurningExisting);
        ShowIt(CaptionOutputHost, BurningExisting || mode == CaptionOutput.Burn);
        CaptionOutputHint.Text = BurningExisting ? "跳过识别与翻译，直接将字幕烧入画面。保留全部音轨，仅输出视频。" : mode switch
        {
            CaptionOutput.Soft => "保留原音视频，仅输出 MKV。播放时可开关字幕。",
            CaptionOutput.Burn => "字幕固定在画面上，保留全部音轨，仅输出视频。",
            _ => "处理列表中全部视频，每个视频单独生成 SRT。"
        };
    }

    void ResetCaptions(object sender, RoutedEventArgs e)
    {
        burnFiles.Clear();
        GenerateMode.IsChecked = true;
        foreach (var box in new[]{Spoken,TranslateTo,CaptionContent,CaptionFormat,SpeechTrack,RecognitionModel})
            box.SelectedIndex = 0;
        DetectSpeech.IsChecked = true;
        JapaneseModel.IsChecked = true;
        ApplyPage(captionOutput = new PageOptions { Audio=1 });
        UpdateRateHint();
        Status.Text = "AI 字幕设置已重置";
    }

    void RefreshModelInfo()
    {
        var settings = CaptionSettings();
        TranslateTo.IsEnabled = settings.Text != CaptionText.Original;
        bool japanese = TranslateTo.IsEnabled && settings.Target == "zh" && settings.Language is "auto" or "ja";
        ShowIt(JapaneseModel, japanese);
        string Size(bool translate, string? language = null)
        {
            var n = processor.Models.Missing(language == null ? settings : settings with {Language=language}, translate);
            return n > 0 ? $"约 {n/1048576d:N0} MB" : "已缓存";
        }
        string models = $"识别 {Size(false)}";
        if (japanese && settings.JapaneseModel)
        {
            models += $"  ·  日译中 {Size(true,"ja")}";
            if (settings.Language == "auto") models += $"\n其他语言翻译 {Size(true)}";
        }
        else if (settings.NeedsTranslation(settings.Language)) models += $"  ·  翻译 {Size(true)}";
        ModelInfo.Text = models +
            (settings.Recognition==SpeechModel.Fusion ? "\nTurbo 和 large-v2 依次识别，复核后合并，耗时较长。" : "") +
            "\n首次使用按需确认下载，处理全程在本机完成。" +
            (settings.Language=="auto" ? "\n粤语建议手动指定，以免与普通话混淆。" : "");
        ModelInfo.ToolTip = processor.Models.Home;
    }

    void RefreshCaptions()
    {
        if (BurningExisting) return;
        int tracks = Math.Max(1, previewAsset?.Source.Audio.Count() ?? 0);
        if (SpeechTrack.Items.Count != tracks)
        {
            int previous = SpeechTrack.SelectedIndex;
            Init(SpeechTrack, Enumerable.Range(1,tracks).Select(n=>$"第 {n} 条音轨").ToArray());
            if (previous >= 0 && previous < tracks) SpeechTrack.SelectedIndex = previous;
        }
        RefreshModelInfo();
    }

    async void QueueCaptions(object sender, RoutedEventArgs e) => await SubmitCaptions(sender);

    async Task SubmitCaptions(object sender)
    {
        try
        {
            if (importsActive > 0) throw new ArgumentException("请等待素材导入完成。");
            if (assets.Count == 0) throw new ArgumentException("请先添加视频。");
            if (!Path.IsPathFullyQualified(Output.Text)) throw new ArgumentException("请选择完整的输出路径。");
            if (BurningExisting)
            {
                if (Files.SelectedItems.Count == 0) throw new ArgumentException("请先选择要烧录的视频。");
                var matches = await RefreshSubtitleFile();
                if (matches == null)
                {
                    if (BurningExisting) CaptionScroll.ScrollToTop();
                    return;
                }
                EnqueueVideo(sender == StartCaptions, subtitles: matches);
                return;
            }
            var options = CaptionSettings();
            if (options.Output == CaptionOutput.Burn)
            {
                EnqueueVideo(sender == StartCaptions, options);
                return;
            }
            var jobs = assets.Select(a => new Job { Files = [a.Path], Output = Output.Text, Captions = options }).ToArray();
            SubmitJobs(jobs, sender == StartCaptions, true);
        }
        catch (Exception ex) { Error(ex); }
    }
}
