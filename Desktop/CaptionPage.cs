using Microsoft.Win32;
using System.IO;
using System.Text;
using System.Windows;
using VideoEngine;

namespace Studio;

public partial class MainWindow
{
    static readonly string[] Languages = Processor.Languages.Keys.ToArray();
    readonly Dictionary<string, (string Path, Cue[] Cues)> drafts = [];
    readonly HashSet<string> editedDrafts = [];
    readonly List<string> cuePreviews = [];
    Cue[] cues = [];
    bool switchingCue;
    readonly HashSet<(bool Translation,long Bytes)> declinedModels = [];

    void SetupCaptions()
    {
        Init(Spoken, ["自动识别", .. Processor.Languages.Values]);
        Init(TranslateTo, Languages.Select(Processor.TargetName).ToArray());
        Init(CaptionContent, "译文", "双语 · 译文在上", "仅原文");
        Init(CaptionFormat, "外挂字幕 · SRT", "可开关字幕 · 仅 MKV", "烧录到画面 · 仅视频");
        CaptionFormat.SelectionChanged += (_, _) => RefreshCaptionOutput();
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
        CuePicker.SelectionChanged += (_, _) =>
        {
            switchingCue = true;
            int i = CuePicker.SelectedIndex;
            CueText.Text = i >= 0 ? cues[i].Text : "";
            switchingCue = false;
        };
        CueText.TextChanged += (_, _) =>
        {
            int i = CuePicker.SelectedIndex;
            if (switchingCue || i < 0 || previewAsset == null) return;
            cues[i] = cues[i] with { Text = CueText.Text };
            editedDrafts.Add(previewAsset.Key);
        };
    }

    CaptionOptions CaptionSettings() => new(Spoken.SelectedIndex == 0 ? "auto" : Languages[Spoken.SelectedIndex-1],
        (CaptionText)CaptionContent.SelectedIndex,
        (CaptionOutput)CaptionFormat.SelectedIndex, Audio: SpeechTrack.SelectedIndex,
        Target: Languages[TranslateTo.SelectedIndex], DetectSpeech: DetectSpeech.IsChecked == true,
        JapaneseModel: JapaneseModel.IsChecked == true, Recognition: (SpeechModel)RecognitionModel.SelectedIndex);

    void RefreshCaptionOutput()
    {
        var mode = (CaptionOutput)CaptionFormat.SelectedIndex;
        ShowIt(CaptionOutputHost, mode == CaptionOutput.Burn);
        CaptionOutputHint.Text = mode switch
        {
            CaptionOutput.Soft => "保留原音视频，仅输出 MKV。播放时可开关字幕。",
            CaptionOutput.Burn => "字幕固定在画面上，保留全部音轨，仅输出视频。",
            _ => "处理列表中全部视频，每个视频单独生成 SRT。"
        };
    }

    void ResetCaptions(object sender, RoutedEventArgs e)
    {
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
        int tracks = Math.Max(1, previewAsset?.Source.Audio.Count() ?? 0);
        if (SpeechTrack.Items.Count != tracks)
        {
            int previous = SpeechTrack.SelectedIndex;
            Init(SpeechTrack, Enumerable.Range(1,tracks).Select(n=>$"第 {n} 条音轨").ToArray());
            if (previous >= 0 && previous < tracks) SpeechTrack.SelectedIndex = previous;
        }
        RefreshModelInfo();
        var a = previewAsset;
        var recent = a == null ? null : queue.LastOrDefault(t => t.Job.Captions != null && t.State == "已完成" &&
            PathKey(t.Job.Files[0]) == a.Key && t.Result.EndsWith(".srt", StringComparison.OrdinalIgnoreCase) && File.Exists(t.Result));
        if (a != null && recent != null && !editedDrafts.Contains(a.Key) && drafts.GetValueOrDefault(a.Key).Path != recent.Result)
        {
            try { drafts[a.Key] = (recent.Result, Cue.Read(recent.Result)); }
            catch (Exception ex) { Status.Text = ex.Message; }
        }
        var draft = a == null ? default : drafts.GetValueOrDefault(a.Key);
        cues = draft.Cues ?? [];
        CuePicker.ItemsSource = cues.Select((c,i) => $"{i+1}   ·   {c.Range}").ToArray();
        CuePicker.SelectedIndex = cues.Length == 0 ? -1 : 0;
        ShowIt(CueEditor, cues.Length > 0);
        EditHint.Text = cues.Length == 0 ? "生成外挂字幕后可在这里校对，也可以打开已有的 SRT。" :
            Path.GetFileName(draft.Path) + (recent != null && draft.Path != recent.Result ? " · 已保留当前校对稿" : "");
        EditHint.ToolTip = draft.Path;
    }

    void QueueCaptions(object sender, RoutedEventArgs e)
    {
        try
        {
            if (importsActive > 0) throw new ArgumentException("请等待素材导入完成。");
            if (assets.Count == 0) throw new ArgumentException("请先添加视频。");
            if (!Path.IsPathFullyQualified(Output.Text)) throw new ArgumentException("请选择完整的输出路径。");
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

    void OpenCaptions(object sender, RoutedEventArgs e)
    {
        try
        {
            if (previewAsset == null) throw new ArgumentException("请先选择视频。");
            var dialog = new OpenFileDialog { Filter = "UTF-8 字幕|*.srt" };
            if (dialog.ShowDialog(this) != true) return;
            if (cues.Length > 0 && new PromptDialog("替换当前校对稿？","尚未保存的修改会丢失。","替换") { Owner=this }.ShowDialog()!=true) return;
            drafts[previewAsset.Key] = (dialog.FileName, Cue.Read(dialog.FileName));
            editedDrafts.Add(previewAsset.Key);
            RefreshCaptions();
        }
        catch (Exception ex) { Error(ex); }
    }

    void WriteCues(string path)
    {
        if (cues.Any(c => string.IsNullOrWhiteSpace(c.Text) || c.Text.Trim().ReplaceLineEndings("\n").Split('\n').Any(string.IsNullOrWhiteSpace)))
            throw new ArgumentException("字幕内容不能留空或包含空行。");
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        using var writer = new StreamWriter(stream, new UTF8Encoding(true));
        writer.Write(Cue.Serialize(cues));
    }

    void PreviewCue(object sender, RoutedEventArgs e)
    {
        if (previewAsset == null || CuePicker.SelectedIndex < 0) return;
        try
        {
            var path = Path.Combine(Path.GetTempPath(), $"VTool-preview-{Guid.NewGuid():N}.srt");
            WriteCues(path);
            ClearCuePreviews();
            cuePreviews.Add(path);
            OpenPreview(previewAsset, cues[CuePicker.SelectedIndex].Start/1000d, false, subtitles:path);
        }
        catch (Exception ex) { Error(ex); }
    }

    void ClearCuePreviews()
    {
        foreach (var file in cuePreviews.ToArray())
        {
            try { File.Delete(file); cuePreviews.Remove(file); }
            catch (IOException) { } // VLC may still be reading the previous cue. Retry at exit.
        }
    }

    void SaveCues(object sender, RoutedEventArgs e)
    {
        if (previewAsset == null) return;
        try
        {
            var dialog = new SaveFileDialog { Filter="UTF-8 字幕|*.srt", DefaultExt=".srt", OverwritePrompt=false,
                FileName=Path.GetFileNameWithoutExtension(previewAsset.Path)+"_校对.srt", InitialDirectory=Output.Text };
            if (dialog.ShowDialog(this) != true) return;
            if (File.Exists(dialog.FileName)) throw new IOException("文件已存在，请换一个名称保存副本。");
            WriteCues(dialog.FileName);
            Status.Text = "已保存校对字幕  ·  " + dialog.FileName;
        }
        catch (Exception ex) { Error(ex); }
    }
}
