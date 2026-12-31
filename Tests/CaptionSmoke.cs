using System.IO;
using VideoEngine;

namespace Studio;

public partial class MainWindow
{
    async Task CaptionSmoke(string folder, Action<string> capture)
    {
        void Check(bool ok, string what) { if (!ok) throw new Exception("AI subtitles " + what); }
        var video = assets.Single();
        var root = Path.GetDirectoryName(video.Path)!;
        Nav.SelectedIndex = 1;
        Nav.SelectedIndex = CaptionTab;
        UpdateLayout();
        Check(CaptionPanel.IsVisible && !Options.IsVisible && !QueuePage.IsVisible &&
            !SliceCount.IsVisible && CaptionSettings() == new CaptionOptions(), "defaults");
        capture("ai");
        bool sawPrompt = false;
        var closer = new System.Windows.Threading.DispatcherTimer { Interval=TimeSpan.FromMilliseconds(100) };
        closer.Tick += (_,_) =>
        {
            if (OwnedWindows.OfType<PromptDialog>().FirstOrDefault() is not { } dialog) return;
            sawPrompt = dialog.Title.Contains("下载本地识别模型");
            dialog.DialogResult = false;
            closer.Stop();
        };
        closer.Start();
        Check(!await processor.ConfirmModelDownload!(false,1024) && sawPrompt,"confirmation");
        Check(!await processor.ConfirmModelDownload!(false,1024),"repeated prompt");
        declinedModels.Clear();
        Check(JapaneseModel.IsVisible && ModelInfo.Text.Contains("日译中") && ModelInfo.Text.Contains("其他语言"), "auto models");
        Spoken.SelectedItem = "日语";
        Check(JapaneseModel.IsVisible && !ModelInfo.Text.Contains("其他语言"), "Japanese model");
        TranslateTo.SelectedItem = "英语";
        Check(!JapaneseModel.IsVisible, "other language pair");
        TranslateTo.SelectedIndex = 0;
        JapaneseModel.IsChecked = false;
        Check(!CaptionSettings().JapaneseModel && !ModelInfo.Text.Contains("日译中"), "generic model");
        Spoken.SelectedItem = "粤语";
        Check(RecognitionModel.IsVisible && RecognitionModel.SelectedIndex==0 && CaptionSettings().Language=="yue", "Cantonese");
        RecognitionModel.SelectedIndex=2;
        Check(CaptionSettings().Recognition==SpeechModel.Fusion && RecognitionModel.Text.Contains("智能融合")
            && ModelInfo.Text.Contains("large-v2"), "fusion model");
        capture("ai-fusion");
        RecognitionModel.SelectedIndex=1;
        var high = CaptionSettings();
        Check(high.Recognition==SpeechModel.LargeV2 && RecognitionModel.Text.Contains("large-v2"), "large-v2 selection");
        RecognitionModel.SelectedIndex=0;
        Check(high.Recognition==SpeechModel.LargeV2 && CaptionSettings().Recognition==SpeechModel.Turbo, "model snapshot");
        RecognitionModel.SelectedIndex=2;
        CaptionContent.SelectedIndex = 2;
        Check(!TranslateTo.IsEnabled && !ModelInfo.Text.Contains("翻译"), "original");
        DetectSpeech.IsChecked = false;
        Check(!CaptionSettings().DetectSpeech, "manual detection override");
        ResetCaptions(this,new());
        Check(CaptionSettings()==new CaptionOptions() && RecognitionModel.Text.Contains("Turbo"), "model reset");
        await Import([Path.Combine(root,"chinese.mp4")]);
        Output.Text = folder;
        CaptionContent.SelectedIndex = 2;
        if (Environment.GetEnvironmentVariable("VTOOL_BURN_TEST") == "1")
        {
            await BurnSmoke(folder, capture);
            return;
        }
        RecognitionModel.SelectedIndex=2;
        QueueCaptions(AddCaptions,new());
        QueueCaptions(AddCaptions,new());
        Check(queue.Count==2 && queue.All(t=>t.Job.Captions is
            { Text: CaptionText.Original, Recognition: SpeechModel.Fusion } &&
            t.Settings.Contains("智能融合")), "fusion batch dedupe");
        QueueCaptions(StartCaptions,new());
        RecognitionModel.SelectedIndex=0;
        for (int i=0; i<2100 && running; i++) await Task.Delay(100);
        Check(queue.All(t=>t.State=="已完成" && File.Exists(t.Result)),string.Join(" / ",queue.Select(q=>q.Info)));
        Nav.SelectedIndex = CaptionTab;
        Files.SelectedIndex = 0;
        UpdateLayout();
        Check(cues.Length>0 && CueEditor.IsVisible, "load generated SRT");
        var original = File.ReadAllText(queue[0].Result);
        CueText.Text = "字幕校对测试";
        var edited = Path.Combine(folder,"校对.srt");
        WriteCues(edited);
        Check(Cue.Read(edited)[0].Text == CueText.Text && File.ReadAllText(queue[0].Result)==original,"edit copy");
        PreviewCue(this,new());
        for (int i=0;i<60 && (!player.IsPlaying || player.Spu<0);i++) await Task.Delay(100);
        Check(player.IsPlaying && player.Spu>=0, $"VLC cue preview {player.State} {player.Spu}");
        capture("ai-edit");
        ThemeClick(this,new());
        Files.SelectedIndex = 1;
        Files.SelectedIndex = 0;
        Check(CueText.Text=="字幕校对测试","draft");
        Nav.SelectedIndex = 2;
        Check(Options.IsVisible && !CaptionPanel.IsVisible,"navigation");
        Nav.SelectedIndex = CaptionTab;
        CaptionFormat.SelectedIndex = (int)CaptionOutput.Soft;
        Check(CaptionFormat.Text.Contains("MKV") && !CaptionFormat.Text.Contains("SRT") &&
            !CaptionOutputHint.Text.Contains("SRT"), "MKV only option");
        var originals = Directory.GetFiles(folder, "*.srt").ToDictionary(f => f, File.ReadAllText);
        QueueCaptions(StartCaptions,new());
        for (int i=0; i<1200 && running; i++) await Task.Delay(100);
        Check(!running && queue.Count==4 && queue.Skip(2).All(t=>t.State=="已完成" && File.Exists(t.Result) &&
            t.Result.EndsWith(".mkv") && t.Settings.Contains("Turbo") && t.Settings.Contains("MKV") && !t.Settings.Contains("SRT") &&
            !t.Info.Contains("SRT")), string.Join(" / ",queue.Select(q=>q.Info)));
        Check(Directory.GetFiles(folder,"*.srt").Length == originals.Count &&
            originals.All(p => File.ReadAllText(p.Key) == p.Value), "preserve sidecars");
        Nav.SelectedIndex = CaptionTab;
        Check(CueText.Text=="字幕校对测试", "keep draft after MKV export");
        using (var media = new LibVLCSharp.Shared.Media(vlc,new Uri(queue[2].Result)))
        {
            media.AddOption(":no-sub-autodetect-file");
            player.Play(media);
            for (int i=0;i<60 && (!player.IsPlaying || player.SpuCount<2);i++) await Task.Delay(100);
            var track = player.SpuDescription.Single(t=>t.Id>=0).Id;
            foreach (int id in new[]{track, -1, track})
            {
                player.SetSpu(id);
                for(int i=0;i<10 && player.Spu!=id;i++) await Task.Delay(100);
                Check(player.IsPlaying && player.Spu==id, "MKV subtitle toggle");
            }
            player.Stop();
        }
        ResetCaptions(this,new());
        Check(CaptionSettings()==new CaptionOptions(),"reset");
        capture("ai-dark");
        File.WriteAllText(Path.Combine(folder,"result.txt"),"PASS local captions, MKV toggle, queue, drafts, player, themes");
    }
}
