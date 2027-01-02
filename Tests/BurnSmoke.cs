using System.IO;
using System.Windows.Controls;
using VideoEngine;

namespace Studio;

public partial class MainWindow
{
    async Task ExistingBurnSmoke(string folder, Action<string> capture)
    {
        void Check(bool ok, string what) { if (!ok) throw new Exception("Existing burn " + what); }
        bool requested = false;
        processor.ConfirmModelDownload = (_, _) => { requested = true; return Task.FromResult(false); };
        // Isolate all sidecars from the caller's sample files, even on a failed test.
        var first = Path.Combine(Directory.CreateDirectory(Path.Combine(folder, "A")).FullName, "片段 01.final.mp4");
        var second = Path.Combine(Directory.CreateDirectory(Path.Combine(folder, "B")).FullName, Path.GetFileName(first));
        File.Copy(assets[0].Path, first);
        File.Copy(assets[1].Path, second);
        assets.Clear();
        ExistingMode.IsChecked = true;
        await Import([first, second]);
        CheckFiles([assets[0]]);
        var srt = Path.ChangeExtension(first, ".srt");
        var vtt = Path.ChangeExtension(second, ".vtt");
        File.WriteAllText(Path.ChangeExtension(first, ".zh.srt"), "not an exact match");
        UpdateLayout();
        Check(ExistingPanel.IsVisible && !RecognitionPanel.IsVisible && !RecognitionModel.IsVisible &&
              VideoSettings.IsVisible && !Fast.IsVisible && UseSourceRate && SelectedHeight == 0, "mode");
        await SubmitCaptions(AddCaptions);
        Check(queue.Count == 0 && SubtitleScope.Text.Contains("选择字幕") && submissionErrors.Last()==SubtitleScope.Text, "missing file");
        File.WriteAllText(srt, "");
        await SubmitCaptions(AddCaptions);
        Check(queue.Count == 0 && SubtitleScope.Text.Contains("为空"), "empty file");
        File.WriteAllText(srt, Cue.Serialize([new Cue(500, 1800, "中文字幕 Test")]));
        await RefreshSubtitleFile();
        Check(SubtitleName.Text == Path.GetFileName(srt) && SubtitleScope.Text.Contains("自动匹配"), "same name");
        capture("existing");
        await SubmitCaptions(AddCaptions);
        Check(queue.Count == 1 && queue[0].Job.External == srt, "single selection");
        CheckFiles(assets);
        await SubmitCaptions(AddCaptions);
        Check(queue.Count == 1 && ChooseSubtitle.IsEnabled && SubtitleScope.Text.Contains(assets[1].Name), "missing pair");
        File.WriteAllText(Path.ChangeExtension(second, ".VTT"), "WEBVTT\n\n00:00:00.500 --> 00:00:01.800\nSecond\n");
        var originals = new[] { srt, vtt }.ToDictionary(f => f, File.ReadAllText);
        Files.UnselectAll();
        Files.SelectedIndex = 1;
        CheckFiles([assets[1]]);
        Nav.SelectedIndex = 0;
        Check(!ExistingPanel.IsVisible && External.Text == "" && Burn.IsChecked != true, "encode isolation");
        Nav.SelectedIndex = CaptionTab;
        await RefreshSubtitleFile();
        Check(SubtitleName.Text == Path.GetFileName(vtt) && JobInputs().Count == 1, "restore");
        CheckFiles(assets);
        ThemeClick(this, new());
        await RefreshSubtitleFile();
        Check(SubtitleName.Text.Contains("2 / 2") && burnFiles.Count == 0, "automatic batch");
        capture("existing-batch");
        await SubmitCaptions(StartCaptions);
        for (int i = 0; i < 600 && running; i++) await Task.Delay(100);
        Check(!requested && !running && queue.Count == 2 && queue.All(t => t.State == "已完成" &&
            t.Job is { Captions: null, Fast: false, Burn: true, Audio: "all" } && t.Name.Contains("已有字幕烧录")),
            string.Join(" / ", queue.Select(t => t.Info)));
        Check(queue[1].Job.External == vtt && originals.All(p => File.ReadAllText(p.Key) == p.Value)
            && Directory.GetFiles(folder, "*.srt").Length == 0, "file isolation");
        Check(Path.GetFileName(queue[0].Result) == "片段 01.final_字幕.mp4" &&
              Path.GetFileName(queue[1].Result) == "片段 01.final_字幕 (1).mp4", "same-name output collision");
        foreach (var t in queue)
        {
            var output = await processor.Inspect(t.Result);
            var source = assets.Single(a => a.Path == t.Job.Files[0]).Source;
            Check(!output.Subs.Any() &&
                  output.Audio.Count() == source.Audio.Count() && output.Video.Height == source.Video.Height, "streams");
        }
        Nav.SelectedIndex = CaptionTab;
        ResetCaptions(this, new());
        UpdateLayout();
        Check(!BurningExisting && !ExistingPanel.IsVisible && RecognitionModel.IsVisible &&
            burnFiles.Count == 0 && queue[0].Job.External == srt && CaptionSettings() == new CaptionOptions(), "reset");
        ExistingMode.IsChecked = true;
        var ass = Path.Combine(folder, "styled.ass");
        var ssa = Path.Combine(folder, "legacy.ssa");
        File.WriteAllText(ass, "[Script Info]\nScriptType: v4.00+\n[Events]\n" +
            "Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\n" +
            "Dialogue: 0,0:00:00.50,0:00:01.80,Default,,0,0,0,,Styled");
        File.WriteAllText(ssa, "[Script Info]\nScriptType: v4.00\n[Events]\n" +
            "Format: Marked, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\n" +
            "Dialogue: Marked=0,0:00:00.50,0:00:01.80,Default,,0,0,0,,Legacy");
        Files.UnselectAll();
        Files.SelectedIndex = 0;
        CheckFiles([assets[0]]);
        File.Copy(ass, Path.ChangeExtension(first, ".ass"));
        await SubmitCaptions(AddCaptions);
        Check(queue.Count == 2 && SubtitleScope.Text.Contains("多个同名"), "ambiguous file");
        UseSubtitle(Path.Combine(folder,"missing.srt"));
        await SubmitCaptions(AddCaptions);
        Check(queue.Count == 2 && SubtitleScope.Text.Contains("不存在"), "missing manual override");
        UseSubtitle(ass);
        Files.SelectedIndex = 1;
        CheckFiles([assets[1]]);
        await RefreshSubtitleFile();
        Check(SubtitleName.Text == Path.GetFileName(vtt), "ignore stale selection");
        UseSubtitle(ssa);
        CheckFiles(assets);
        Format.SelectedIndex = 1;
        Bitrate.Text = "1200";
        ExportName.Text = "Styled";
        for (int n = 0; n < 150 && !Device.IsEnabled; n++) await Task.Delay(100);
        Device.SelectedIndex = 1;
        bool confirmed = false;
        var scopeTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        scopeTimer.Tick += (_, _) =>
        {
            var prompt = OwnedWindows.OfType<PromptDialog>().FirstOrDefault(d => d.IsVisible);
            if (prompt == null) return;
            confirmed = prompt.ApplyScope.IsVisible && Equals(prompt.ApplyScope.Content,
                new PromptDialog.ParameterSource(Path.GetFileName(second), second, true));
            prompt.DialogResult = confirmed;
        };
        scopeTimer.Start();
        try { await ApplyToChecked(); }
        finally { scopeTimer.Stop(); }
        Check(confirmed && EditorOptions(assets[0]).Rate=="1200", "same name paths and apply");
        await SubmitCaptions(StartCaptions);
        for (int i = 0; i < 600 && running; i++) await Task.Delay(100);
        Check(!running && !requested && queue.Count == 4 && queue.Skip(2).All(t => t.State == "已完成" &&
              t.Job is { Device: "cpu", Format: "mkv", Bitrate: 1200 } && File.Exists(t.Result)),
              string.Join(" / ", queue.Select(t => t.Info)));
        Check(queue[2].Job.External == ass && queue[3].Job.External == ssa, "manual override");
        Check(MatchSubtitle(Path.ChangeExtension(ass, ".mp4"), null).Path == ass &&
              MatchSubtitle(Path.ChangeExtension(ssa, ".mkv"), null).Path == ssa, "ASS and SSA detection");
        File.WriteAllText(Path.Combine(folder, "result.txt"), "PASS automatic pairing, conflicts, manual overrides, selected batch, no models and isolation");
    }

    async Task BurnSmoke(string folder, Action<string> capture)
    {
        void Check(bool ok, string what) { if (!ok) throw new Exception("AI burn " + what); }
        var original = Path.Combine(folder, "english.srt");
        async Task Finish()
        {
            // Two sequential CPU speech recognitions can exceed a minute on their own.
            for (int i=0;i<2400 && running;i++) await Task.Delay(100);
            Check(!running && queue.All(t=>t.State=="已完成" && File.Exists(t.Result)), string.Join("\n",queue.Select(q=>q.Info)));
            Check(queue.All(t=>!t.Settings.Contains("SRT") && !t.Info.Contains("SRT") &&
                Path.GetExtension(t.Result)=="."+t.Job.Format), "queue result");
            Check(Directory.GetFiles(folder,"*.srt").SequenceEqual(new[]{original}) &&
                File.ReadAllText(original)=="existing subtitle", "sidecar protection");
            File.AppendAllLines(Path.Combine(folder,"jobs.txt"),queue.Select(q=>q.Settings+" "+q.Info));
        }
        File.WriteAllText(original, "existing subtitle");
        var lower = Resolutions.Single(box => (int)box.Tag == 480);
        Nav.SelectedIndex = 0;
        Bitrate.Text = "2100";
        ExportName.Text = "转码";
        Format.SelectedIndex = 2;
        Fast.IsChecked = true;
        RefreshOptions();
        Nav.SelectedIndex = CaptionTab;
        Check(!VideoSettings.IsVisible && !EncodeBox.IsVisible,"external mode");
        CaptionFormat.SelectedIndex = 2;
        UpdateLayout();
        Check(EncodeBox.IsVisible && !Fast.IsVisible && !ResetEncodeButton.IsVisible && !SubBox.IsVisible &&
            Format.SelectedIndex == 0 && Codec.SelectedIndex == 0 && ExportName.Text=="" &&
            UseSourceRate && SelectedHeight==0 && lower.IsVisible,"defaults");
        capture("burn-default");
        SetMatchingTestOptions();
        QueueCaptions(AddCaptions,new());
        Check(queue.Count==2,"enqueue");
        for (int i=0;i<assets.Count;i++)
        {
            var job=queue[i].Job;
            Check(job.Burn && !job.Fast && job.Audio=="all" && job.LimitToSource && job.Device=="auto" && job.Fallback &&
                job.Heights.SequenceEqual(new[]{0}) && job.Bitrate==Processor.SourceKbps(assets[i].Source,assets[i].Bytes),
                "per-file rate, resolution and audio");
        }
        SetMatchingTestOptions();
        QueueCaptions(StartCaptions,new());
        await Finish();
        Nav.SelectedIndex = CaptionTab;
        Check(!CaptionOutputHint.Text.Contains("SRT") &&
            !CaptionFormat.Text.Contains("SRT"), "video only");
        Format.SelectedIndex = 3;
        Codec.SelectedIndex = 2;
        SetMatchingTestOptions();
        QueueCaptions(AddCaptions,new());
        Check(queue.Count==2 && RateHint.Text.Contains("AV1"),"invalid codec/container");
        Format.SelectedIndex = 1;
        Codec.SelectedIndex = 1;
        for(int n=0;n<150 && !Device.IsEnabled;n++)await Task.Delay(100);
        Device.SelectedIndex = 1;
        Fallback.IsChecked = false;
        lower.IsChecked = true;
        Fps.SelectedIndex = 2;
        Bitrate.Text = "1400";
        ExportName.Text = "测试.mkv";
        SizeTarget.SelectedIndex = 1;
        Check(!Quality.IsEnabled && !Bitrate.IsEnabled,"size priority");
        SetMatchingTestOptions();
        QueueCaptions(AddCaptions,new());
        Check(queue.Count==4 && queue[2].Job.Bitrate==Estimate(assets[0],"all").Rate(TargetPercent,"mkv"),"size budget");
        queue.RemoveAt(3);
        queue.RemoveAt(2);
        SizeTarget.SelectedIndex = 0;
        Check(!Quality.IsEnabled && Bitrate.IsEnabled,"manual rate");
        Bitrate.Clear();
        Quality.SelectedIndex = 1;
        CaptionFormat.SelectedIndex = 1;
        Check(!VideoSettings.IsVisible,"soft hide");
        SetMatchingTestOptions();
        QueueCaptions(AddCaptions,new());
        Check(queue.Count==4 && queue[2].Job.Captions?.Output==CaptionOutput.Soft &&
            !queue[2].Job.Burn && queue[2].Job.OutputName=="","soft isolation");
        queue.RemoveAt(3);
        queue.RemoveAt(2);
        CaptionFormat.SelectedIndex = 2;
        Nav.SelectedIndex = 0;
        Check(Bitrate.Text=="2100" && Format.SelectedIndex==2 && ExportName.Text=="转码" && Fast.IsChecked==true,"encode isolation");
        Nav.SelectedIndex = CaptionTab;
        Check(Format.SelectedIndex==1 && Codec.SelectedIndex==1 && QualityId==0 && lower.IsChecked==true && !UseSourceRate,"burn restore");
        ThemeClick(this,new());
        Quality.BringIntoView();
        UpdateLayout();
        capture("burn-settings");
        SetMatchingTestOptions();
        QueueCaptions(AddCaptions,new());
        var custom = queue[2].Job;
        Check(queue.Count==4 && custom.OutputName=="测试_001" && custom.Quality==18 && custom.Bitrate==0 &&
            custom.Codec=="hevc" && custom.Format=="mkv" && custom.Device=="cpu" && !custom.Fallback &&
            custom.Fps==25 && custom.Heights.SequenceEqual([480]) && queue[2].Settings.Contains("MKV"),"custom snapshot");
        ResetCaptions(this,new());
        CaptionFormat.SelectedIndex=2;
        Check(UseSourceRate && SelectedHeight==0 && Format.SelectedIndex==0 &&
              queue[2].Job==custom && custom.Heights.SequenceEqual([480]),"reset");
        Nav.SelectedIndex=QueueTab;
        StartQueue(this,new());
        await Finish();
        foreach (var file in Directory.GetFiles(folder,"测试*.mkv"))
        {
            var output = await processor.Inspect(file);
            Check(output.Video.Codec=="hevc" && output.Video.Height==480 && output.Video.FrameRate=="25/1" && !output.Subs.Any(),"actual MKV");
        }
        Check(Directory.GetFiles(folder,"测试*.mkv").Length==2 && Directory.GetFiles(folder,"*_字幕.mp4").Length==2,"output count");
        File.WriteAllText(Path.Combine(folder,"result.txt"),"PASS burn, per-file defaults, single resolution, queue, reset and isolation");
    }
}
