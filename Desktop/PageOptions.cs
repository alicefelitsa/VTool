using System.Windows;
using System.Windows.Controls;
using VideoEngine;

namespace Studio;

public partial class MainWindow
{
    // The first menu item uses the source rate. Other IDs index QualityPresets.Levels.
    const int AutoQuality = -1;
    int QualityId
    {
        get => Quality.SelectedIndex <= 0 ? AutoQuality : Quality.SelectedIndex - 1;
        set => Quality.SelectedIndex = value >= 0 && value < QualityPresets.Levels.Length ? value + 1 : 0;
    }


    record PageOptions
    {
        public string Name { get; init; } = "";
        public int Format { get; init; }
        public int CopyFormat { get; init; }
        public int Codec { get; init; }
        public int Quality { get; init; } = AutoQuality;
        public int Fps { get; init; }
        public int Height { get; init; }
        public string Device { get; init; } = "auto";
        public bool Fast { get; init; }
        public bool Fallback { get; init; } = true;
        public int Target { get; init; }
        public string Rate { get; init; } = "";
        public int Audio { get; init; }
        public int Subs { get; init; }
        public int[] AudioIds { get; init; } = [];
        public int[] SubIds { get; init; } = [];
        public string External { get; init; } = "";
        public bool Burn { get; init; }
        public int SliceType { get; init; }
        public int HlsFormat { get; init; }
        public int SliceMode { get; init; }
        public string Seconds { get; init; } = "6";
        public string Parameter { get; init; } = "6";
        public string Prefix { get; init; } = "part";
        public bool Encrypt { get; init; }
        public string Start { get; init; } = "0";
        public string End { get; init; } = "";
        public string Crop { get; init; } = "";
        public int Ratio { get; init; }
        public string Extra { get; init; } = "";
        public string Tail { get; init; } = "";
        public string Percent { get; init; } = "25";
        public int Position { get; init; } = 3;
        public CaptionOptions Speech { get; init; } = new();
    }

    // Edits live only for the current window. Queued jobs have their own snapshots.
    readonly Dictionary<Mode, PageOptions> pages = Enum.GetValues<Mode>().ToDictionary(m => m, _ => new PageOptions());
    PageOptions groupOutput = new();
    PageOptions captionOutput = new() { Audio=1 };
    bool editingCaptions;
    bool applyingPage;
    int detectionId;
    string preferredDevice="auto";
    Layout editorLayout;
    bool Grouped => mode == Mode.Compose && editorLayout is Layout.Join or Layout.Horizontal or Layout.Vertical or Layout.Grid;
    int EditorKey => editingCaptions ? CaptionTab : mode == Mode.Compose ? 10+(int)editorLayout : (int)mode;

    PageOptions EditorOptions(Asset? asset)
    {
        if (Grouped) return groupOutput;
        if (asset == null) return editingCaptions ? captionOutput : pages[mode];
        // Never seed a new video from the active editor or a previous composite.
        return asset.Settings.TryGetValue(EditorKey, out var value) ? value :
            new PageOptions { Audio = editingCaptions ? 1 : 0 };
    }

    void SaveEditor()
    {
        var value = CapturePage();
        if (Grouped) groupOutput = value;
        else if (previewAsset != null) previewAsset.Settings[EditorKey] = value;
        else if (editingCaptions) captionOutput = value;
        else pages[mode] = value;
    }

    void ChangeLayout()
    {
        if (applyingPage || LayoutMode.SelectedIndex < 0) return;
        if (mode == Mode.Compose) SaveEditor();
        editorLayout = (Layout)LayoutMode.SelectedIndex;
        if (mode == Mode.Compose) ApplyPage(EditorOptions(previewAsset));
        RefreshOptions();
    }

    PageOptions CurrentOptions(Asset asset) => asset == previewAsset ? CapturePage() : EditorOptions(asset);

    int? HeightLimit(Asset asset, PageOptions p)
    {
        if (Grouped) return null;
        try { return Processor.OutputHeightLimit(asset.Source.Video, mode, p.Crop); }
        catch (ArgumentException) { return null; } // PrepareJob reports invalid crops at submission.
    }

    int ReferenceHeight(Asset reference, PageOptions source)
    {
        if (Grouped || (editingCaptions
            ? !BurningExisting && source.Speech.Output != CaptionOutput.Burn
            : mode != Mode.Compose && source.Fast)) return 0;
        return source.Height > 0 ? source.Height : HeightLimit(reference, source) ?? 0;
    }

    PageOptions[] SharedOptions(IReadOnlyList<Asset> inputs, Asset reference, PageOptions source, out string? notice)
    {
        var options = new PageOptions[inputs.Count];
        int height = ReferenceHeight(reference, source);
        int smaller = 0, scaled = 0;
        for (int i = 0; i < inputs.Count; i++)
        {
            // Use the shared crop, not the target video's previous edit.
            options[i] = source;
            if (height == 0 || HeightLimit(inputs[i], source) is not int limit) continue;
            if (limit < height) smaller++;
            if (limit > height) scaled++;
            int output = limit > height ? height : 0;
            if (output != source.Height) options[i] = source with { Height = output };
        }
        notice = source.Height == 0 && scaled > 0
            ? $"共用参数时，{scaled} 个视频等比缩至 {height}p，其余保持原尺寸。"
            : source.Height > 0 && smaller > 0 ? $"共用 {height}p 时，{smaller} 个较小的视频保留原尺寸。" : null;
        return options;
    }

    bool SettingsDiffer(IReadOnlyList<Asset> inputs, PageOptions[] options)
    {
        // A shared height cap is displayed as “原始” on equal or smaller sources.
        int height = options.Select(p => p.Height).FirstOrDefault(h => h > 0);
        object Key(int i)
        {
            var p = options[i];
            return BatchKey(p.Height == 0 && height > 0 && HeightLimit(inputs[i], p) <= height ? p with { Height = height } : p);
        }
        var first = Key(0);
        for (int i = 1; i < inputs.Count; i++)
            if (!first.Equals(Key(i))) return true;
        return false;
    }

    void RefreshApplyAction()
    {
        if (applyingPage || closing) return;
        bool available = !Grouped && assets.Count(a => a.Included) > 1;
        if (available)
        {
            // The editor is saved only when switching videos or submitting.
            var inputs = JobInputs();
            var options = inputs.Select(CurrentOptions).ToArray();
            available = SettingsDiffer(inputs, options);
            // Equal presets can still give different results when the current original is smaller.
            int index = inputs.IndexOf(previewAsset!);
            if (!available && index >= 0 && options[index].Height == 0)
            {
                int cap = ReferenceHeight(inputs[index], options[index]);
                available = cap > 0 && inputs.Where((a,i) => options[i].Height == 0
                    ? HeightLimit(a, options[i]) > cap : options[i].Height > cap).Any();
            }
        }
        ShowIt(ApplyParameters, available);
        ApplyParameters.IsEnabled = available && previewAsset?.Included == true && !checkingCopies && importsActive == 0;
    }

    async void ApplyCurrentParameters(object sender, RoutedEventArgs e)
    {
        try { await ApplyToChecked(); }
        catch (Exception ex) { Error(ex); }
    }

    async Task ApplyToChecked()
    {
        if (Grouped || previewAsset is not { Included: true } source || importsActive != 0 || checkingCopies) return;
        var inputs = JobInputs();
        var targets = inputs.Where(item => item != source).ToArray();
        if (targets.Length == 0) return;
        if (mode == Mode.Trim && !CheckCropBatch())
        {
            PromptDialog.Notice(this, "无法应用当前视频参数", Status.Text);
            return;
        }

        var settings = CapturePage();
        var pending = new List<Job>();
        // Validate before writing any target. Existing sidecars are resolved separately at submission.
        var ordered = targets.Prepend(source).ToArray();
        var shared = SharedOptions(ordered, source, settings, out var notice);
        foreach (var (item, options) in ordered.Zip(shared))
        {
            try
            {
                var job = PrepareJob(item, inputs, options, null);
                pending.Add(job);
            }
            catch (ArgumentException ex)
            {
                Status.Text = $"未应用 · {item.Name} · {ex.Message}";
                PromptDialog.Notice(this, "无法应用当前视频参数", $"{item.Name}\n{ex.Message}\n所有视频的设置均保持不变。");
                return;
            }
        }

        if (!await CheckPendingCopies(ordered, pending))
        {
            if (!closing) PromptDialog.Notice(this, "无法应用当前视频参数", Status.Text);
            return;
        }

        var dialog = PromptDialog.ApplySettings(source.Name, source.Path, inputs.Count == assets.Count);
        dialog.ShowHeightNotice(notice);
        dialog.Owner = this;
        if (dialog.ShowDialog() != true || closing) return;
        foreach (var (target, applied) in targets.Zip(shared.Skip(1)))
        {
            // Keep the other AI workflow's hidden fields and each file's subtitle association.
            target.Settings[EditorKey] = BurningExisting ? applied with { Speech = EditorOptions(target).Speech }
                : editingCaptions && applied.Speech.Output != CaptionOutput.Burn
                    ? EditorOptions(target) with { Speech = applied.Speech }
                    : applied;
        }
        ClearAdded();
        RefreshApplyAction();
        UpdateRateHint();
        Status.Text = $"已将「{source.Name}」的参数应用到其他 {targets.Length} 个视频";
    }

    // Compare active choices before resolving source-dependent dimensions, rates and subtitle files.
    object BatchKey(PageOptions p)
    {
        var speech = editingCaptions && !BurningExisting ? EffectiveSpeech(p.Speech) : null;
        if (speech != null && speech.Output != CaptionOutput.Burn) return speech;
        bool compose = mode == Mode.Compose, split = mode == Mode.Split;
        bool fast = !editingCaptions && !compose && p.Fast;
        var layout = compose ? editorLayout : Layout.Join;
        bool overlay = layout is Layout.Pip or Layout.Watermark or Layout.Text;
        bool hls = split && p.SliceType == 0;
        var slice = hls ? (p.HlsFormat == 0 ? Slice.HlsTs : Slice.HlsMp4) : (Slice)p.SliceMode;
        string rate = fast || p.Target != 0 ? "" : p.Rate.Trim();
        string format = formats[fast ? p.CopyFormat : p.Format];
        static string Integer(string s) => int.TryParse(s, out var n) ? n.ToString() : s.Trim();
        static string Time(string s) => s == "" ? "0" : double.TryParse(s, out var n) ? n.ToString() : s.Trim();
        return new
        {
            speech, Name = OutputStem(p.Name, format, split).ToUpperInvariant(), Format = hls ? "" : format, fast,
            Encoder = fast ? null : new
            {
                Codec = hls ? 0 : p.Codec, p.Device, p.Fallback, p.Height, p.Fps, p.Target,
                Rate = Integer(rate), Quality = p.Target == 0 && rate == "" ? p.Quality : 0
            },
            Audio = editingCaptions || layout == Layout.Audio ? null :
                new { p.Audio, Ids = p.Audio == 5 ? string.Join(",", p.AudioIds) : "" },
            Subs = editingCaptions || compose ? null :
                new { p.Subs, Ids = p.Subs == 5 ? string.Join(",", p.SubIds) : "", p.Burn, External = PathKey(p.External) },
            Split = !split ? null : new
            {
                slice, Prefix = p.Prefix.Trim(), Encrypt = slice == Slice.HlsTs && p.Encrypt,
                Parameter = SliceKey(slice, hls ? p.Seconds : p.Parameter)
            },
            Trim = mode != Mode.Trim ? null : new
            {
                Start = Time(p.Start), End = Time(p.End), Crop = CropKey(p.Crop)
            },
            Mix = !compose ? null : new
            {
                Extra = layout == Layout.Text ? p.Extra : PathKey(p.Extra), Tail = layout == Layout.Intro ? PathKey(p.Tail) : "",
                Percent = overlay ? Integer(p.Percent) : "", Position = overlay ? p.Position : 0
            }
        };
    }

    static string OutputStem(string text, string format, bool split)
    {
        string name = split ? "" : text.Trim();
        return name.EndsWith("." + format, StringComparison.OrdinalIgnoreCase) ? name[..^(format.Length + 1)] : name;
    }

    IReadOnlyList<Asset> EditorInputs() => Grouped ? JobInputs() : Files.SelectedItem is Asset asset ? [asset] : [];

    static int[] CheckedIds(Panel tracks) => tracks.Children.OfType<CheckBox>()
        .Where(c=>c.IsChecked==true).Select(c=>(int)c.Tag).ToArray();

    PageOptions CapturePage() => new()
    {
        Name=ExportName.Text, Format=Format.SelectedIndex, CopyFormat=CopyFormat.SelectedIndex, Codec=Codec.SelectedIndex,
        Quality=QualityId, Fps=Fps.SelectedIndex, Height=SelectedHeight,
        Device=Device.IsEnabled && Device.SelectedIndex>=0 ? available[Device.SelectedIndex] : preferredDevice,
        Fast=Fast.IsChecked==true, Fallback=Fallback.IsChecked==true,
        Target=SizeTarget.SelectedIndex, Rate=Bitrate.Text, Audio=AudioRule.SelectedIndex, Subs=SubRule.SelectedIndex,
        AudioIds=CheckedIds(AudioTracks), SubIds=CheckedIds(SubTracks), External=External.Text, Burn=Burn.IsChecked==true,
        SliceType=SliceType.SelectedIndex, HlsFormat=HlsFormat.SelectedIndex, SliceMode=SliceMode.SelectedIndex,
        Seconds=HlsSeconds.Text, Parameter=Parameter.Text, Prefix=Prefix.Text, Encrypt=Encrypt.IsChecked==true,
        Start=Start.Text, End=End.Text, Crop=Crop.Text, Ratio=CropRatio.SelectedIndex,
        Extra=Extra.Text, Tail=EndClip.Text, Percent=Percent.Text, Position=Position.SelectedIndex,
        Speech=editingCaptions ? CaptionSettings() : new()
    };

    void ApplyPage(PageOptions p)
    {
        applyingPage=true;
        try
        {
            NamePanel.Visibility=mode==Mode.Split ? Visibility.Collapsed : Visibility.Visible;
            if (editingCaptions)
            {
                Spoken.SelectedIndex = Array.IndexOf(Languages,p.Speech.Language)+1;
                TranslateTo.SelectedIndex = Math.Max(0,Array.IndexOf(Languages,p.Speech.Target));
                CaptionContent.SelectedIndex = (int)p.Speech.Text;
                CaptionFormat.SelectedIndex = (int)p.Speech.Output;
                RecognitionModel.SelectedIndex = (int)p.Speech.Recognition;
                DetectSpeech.IsChecked = p.Speech.DetectSpeech;
                JapaneseModel.IsChecked = p.Speech.JapaneseModel;
                RefreshCaptions();
                SpeechTrack.SelectedIndex = p.Speech.Audio < SpeechTrack.Items.Count ? p.Speech.Audio : 0;
                RefreshCaptionOutput();
            }
            else if (mode == Mode.Split)
            {
                SliceType.SelectedIndex=p.SliceType; HlsFormat.SelectedIndex=p.HlsFormat; SliceMode.SelectedIndex=p.SliceMode;
                HlsSeconds.Text=p.Seconds; Parameter.Text=p.Parameter; Prefix.Text=p.Prefix; Encrypt.IsChecked=p.Encrypt;
            }
            else if (mode == Mode.Trim)
            {
                Start.Text=p.Start; End.Text=p.End; Crop.Text=p.Crop; SetRatioIndex(p.Ratio);
                if (previewAsset != null) CropEditor.Ratio = CropAspect(previewAsset.Source.Video);
                RefreshCrop();
            }
            else if (mode == Mode.Compose)
            {
                Extra.Text=p.Extra; EndClip.Text=p.Tail; Percent.Text=p.Percent; Position.SelectedIndex=p.Position;
            }
            ExportName.Text=p.Name;
            var suffix = editingCaptions ? "字幕" : Processor.OperationName(mode);
            NameHint.Text=$"留空使用「原名_{suffix}」，批量同名自动编号。";
            Format.SelectedIndex=CopyFormat.SelectedIndex=p.Fast ? p.CopyFormat : p.Format;
            Codec.SelectedIndex=p.Codec; QualityId=p.Quality; Fps.SelectedIndex=p.Fps;
            SelectHeight(p.Height);
            Fast.IsChecked=p.Fast; Fallback.IsChecked=p.Fallback;
            SizeTarget.SelectedIndex=p.Target; Bitrate.Text=p.Rate;
            AudioRule.SelectedIndex=p.Audio; SubRule.SelectedIndex=p.Subs;
            foreach(CheckBox c in AudioTracks.Children) c.IsChecked=p.AudioIds.Contains((int)c.Tag);
            foreach(CheckBox c in SubTracks.Children) c.IsChecked=p.SubIds.Contains((int)c.Tag);
            External.Text=p.External; Burn.IsChecked=p.Burn;
            preferredDevice=p.Device;
        }
        finally { applyingPage=false; }
        UpdateHeightChoices();
        if (IsLoaded) _=Detect(p.Device);
    }

    void ResetPage(object sender,RoutedEventArgs e)
    {
        switch(mode)
        {
            case Mode.Trim: ResetTrim(sender,e); break;
            case Mode.Compose:
                if (!Grouped && previewAsset != null) previewAsset.Settings.Remove(EditorKey);
                applyingPage = true;
                try { ResetMix(sender,e); editorLayout = Layout.Join; }
                finally { applyingPage = false; }
                break;
            case Mode.Split: ResetSlice(sender,e); break;
        }
        ApplyPage(new PageOptions());
        SaveEditor();
        RefreshOptions();
        Status.Text=titles[(int)mode]+"设置已重置";
    }
}
