using Microsoft.Win32;
using System.IO;
using System.Windows;
using VideoEngine;

namespace Studio;

public partial class MainWindow
{
    static readonly string[] Languages = Processor.Languages.Keys.ToArray();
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

    void RefreshSubtitleFile()
    {
        if (!BurningExisting) return;
        var selected = Files.SelectedItems.Cast<Asset>().ToArray();
        ChooseSubtitle.IsEnabled = selected.Length == 1;
        var path = selected.Length == 1 ? burnFiles.GetValueOrDefault(selected[0]) : null;
        SubtitleName.Text = selected.Length switch
        {
            0 => "请先选择视频",
            1 => path == null ? "未选择字幕" : Path.GetFileName(path),
            _ => $"已配字幕 {selected.Count(burnFiles.ContainsKey)} / {selected.Length} 项"
        };
        SubtitleName.ToolTip = path;
        ShowIt(SubtitleScope, assets.Count > 1);
        SubtitleScope.Text = "只处理选中的视频。逐个选择字幕后，可多选视频批量烧录。";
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
        if (Path.GetExtension(path).ToLowerInvariant() is not (".srt" or ".ass" or ".ssa" or ".vtt"))
        {
            Error(new ArgumentException("请选择 SRT、ASS、SSA 或 VTT 字幕文件。"));
            return;
        }
        burnFiles[previewAsset] = path;
        Status.Text = "已选择字幕  ·  " + Path.GetFileName(path);
        RefreshSubtitleFile();
    }

    string BurnFile(Asset asset)
    {
        if (!burnFiles.TryGetValue(asset, out var path))
            throw new ArgumentException($"请为「{asset.Name}」选择字幕文件。");
        if (!File.Exists(path) || new FileInfo(path).Length == 0)
            throw new ArgumentException($"「{asset.Name}」的字幕文件不存在或为空，请重新选择。");
        return path;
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

    void QueueCaptions(object sender, RoutedEventArgs e)
    {
        try
        {
            if (importsActive > 0) throw new ArgumentException("请等待素材导入完成。");
            if (assets.Count == 0) throw new ArgumentException("请先添加视频。");
            if (!Path.IsPathFullyQualified(Output.Text)) throw new ArgumentException("请选择完整的输出路径。");
            if (BurningExisting)
            {
                if (Files.SelectedItems.Count == 0) throw new ArgumentException("请先选择要烧录的视频。");
                RefreshSubtitleFile();
                EnqueueVideo(sender == StartCaptions);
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
