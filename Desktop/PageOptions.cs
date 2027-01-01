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

    void SyncSelected(object sender, RoutedEventArgs e)
    {
        if (Grouped || previewAsset?.Included != true) return;
        var options = CapturePage();
        var selected = JobInputs();
        if (selected.Count < 2) return;
        foreach (var asset in selected)
        {
            try
            {
                var video = asset.Source.Video;
                var area = mode == Mode.Trim ? CropArea.Parse(options.Crop,video) : CropArea.Full(video);
                if (!options.Fast && options.Height > area.Height)
                    throw new ArgumentException("分辨率太低，请改选原始或更小的分辨率。");
            }
            catch (ArgumentException ex)
            {
                Status.Text = $"未同步 · {asset.Name} · {ex.Message}";
                return;
            }
        }
        foreach (var asset in selected) asset.Settings[EditorKey] = options;
        ClearAdded();
        UpdateAssetActions();
        UpdateRateHint();
        Status.Text = $"已将「{previewAsset.Name}」的本页参数同步到 {selected.Count - 1} 个视频";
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
