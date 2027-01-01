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

    bool SettingsDiffer(IEnumerable<PageOptions> settings)
    {
        using var it = settings.GetEnumerator();
        if (!it.MoveNext()) return false;
        var first = BatchKey(it.Current);
        while (it.MoveNext())
            if (!first.Equals(BatchKey(it.Current))) return true;
        return false;
    }

    void RefreshApplyAction()
    {
        if (applyingPage || closing) return;
        bool available = !Grouped && assets.Count(a => a.Included) > 1;
        if (available)
        {
            // The editor is saved only when switching videos or submitting.
            available = SettingsDiffer(assets.Where(a => a.Included)
                .Select(a => a == previewAsset ? CapturePage() : EditorOptions(a)));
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
        if (targets.Length == 0 || mode == Mode.Trim && !CheckCropBatch()) return;

        var settings = CapturePage();
        var pending = new List<Job>();
        // Validate before writing any target. Existing sidecars are resolved separately at submission.
        foreach (var item in inputs)
        {
            try
            {
                if (BurningExisting)
                {
                    if (settings.Height > Processor.OutputHeightLimit(item.Source.Video, mode, ""))
                        throw new ArgumentException("输出分辨率超出原片范围，请重新选择。");
                }
                else
                {
                    var job = PrepareJob(item, inputs, settings, null);
                    if (job.Fast) pending.Add(job);
                }
            }
            catch (ArgumentException ex)
            {
                Status.Text = $"未应用 · {item.Name} · {ex.Message}";
                PromptDialog.Notice(this, "无法应用当前视频参数", $"{item.Name}\n{ex.Message}\n所有视频的设置均保持不变。");
                return;
            }
        }

        if (pending.Count > 0)
        {
            int page = Nav.SelectedIndex;
            var key = BatchKey(settings);
            if (!await CheckPendingCopies(inputs, pending)) return;
            if (page != Nav.SelectedIndex || previewAsset != source || importsActive != 0 ||
                !key.Equals(BatchKey(CapturePage())))
            {
                Status.Text = "当前视频或参数已变化，请重新应用。";
                return;
            }
        }

        var dialog = PromptDialog.ApplySettings(source.Name, source.Path, inputs.Count == assets.Count);
        dialog.Owner = this;
        if (dialog.ShowDialog() != true || closing) return;
        foreach (var target in targets)
        {
            // Keep the other AI workflow's hidden fields and each file's subtitle association.
            target.Settings[EditorKey] = BurningExisting ? settings with { Speech = EditorOptions(target).Speech }
                : editingCaptions && settings.Speech.Output != CaptionOutput.Burn
                    ? EditorOptions(target) with { Speech = settings.Speech }
                    : settings;
        }
        ClearAdded();
        RefreshApplyAction();
        UpdateRateHint();
        Status.Text = $"已将「{source.Name}」的参数应用到其他 {targets.Length} 个视频";
    }

    // Compare active choices before resolving source-dependent dimensions, rates and subtitle files.
    object BatchKey(PageOptions p)
    {
        var speech = editingCaptions && !BurningExisting ? p.Speech : null;
        if (speech != null)
        {
            if (speech.Text == CaptionText.Original) speech = speech with { Target = "", JapaneseModel = false };
            else if (speech.Target != "zh" || speech.Language is not ("ja" or "auto"))
                speech = speech with { JapaneseModel = false };
            if (speech.Output != CaptionOutput.Burn) return speech;
        }
        bool compose = mode == Mode.Compose, split = mode == Mode.Split;
        bool fast = !editingCaptions && !compose && p.Fast;
        var layout = compose ? editorLayout : Layout.Join;
        bool overlay = layout is Layout.Pip or Layout.Watermark or Layout.Text;
        bool hls = split && p.SliceType == 0;
        var slice = hls ? (p.HlsFormat == 0 ? Slice.HlsTs : Slice.HlsMp4) : (Slice)p.SliceMode;
        string rate = fast || p.Target != 0 ? "" : p.Rate.Trim();
        string format = formats[fast ? p.CopyFormat : p.Format];
        static string Number(string s) => double.TryParse(s, out var n) ? n.ToString() : s.Trim();
        return new
        {
            speech, Name = OutputStem(p.Name, format, split).ToUpperInvariant(), Format = hls ? "" : format, fast,
            Encoder = fast ? null : new
            {
                Codec = hls ? 0 : p.Codec, p.Device, p.Fallback, p.Height, p.Fps, p.Target,
                Rate = Number(rate), Quality = p.Target == 0 && rate == "" ? p.Quality : 0
            },
            Audio = editingCaptions || layout == Layout.Audio ? null :
                new { p.Audio, Ids = p.Audio == 5 ? string.Join(",", p.AudioIds) : "" },
            Subs = editingCaptions || compose ? null :
                new { p.Subs, Ids = p.Subs == 5 ? string.Join(",", p.SubIds) : "", p.Burn, External = PathKey(p.External) },
            Split = !split ? null : new
            {
                slice, Prefix = p.Prefix.Trim(), Encrypt = slice == Slice.HlsTs && p.Encrypt,
                Parameter = slice == Slice.Chapter ? "" : slice == Slice.Times ? p.Parameter.Trim() : Number(hls ? p.Seconds : p.Parameter)
            },
            Trim = mode != Mode.Trim ? null : new
            {
                Start = Number(p.Start), End = Number(p.End), Crop = p.Crop.Replace('，', ',').Trim()
            },
            Mix = !compose ? null : new
            {
                Extra = layout == Layout.Text ? p.Extra : PathKey(p.Extra), Tail = layout == Layout.Intro ? PathKey(p.Tail) : "",
                Percent = overlay ? Number(p.Percent) : "", Position = overlay ? p.Position : 0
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
            Resolutions.Single(c => (int)c.Tag == p.Height).IsChecked = true;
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
