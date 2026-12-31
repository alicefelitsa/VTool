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
        Spoken.SelectedItem = "粤语";
        Check(!RecognitionModel.IsEnabled && CaptionSettings().Language=="yue", "Cantonese");
        CaptionContent.SelectedIndex = 2;
        Check(!TranslateTo.IsEnabled && !ModelInfo.Text.Contains("翻译"), "original");
        ResetCaptions(this,new());
        await Import([Path.Combine(root,"chinese.mp4")]);
        Output.Text = folder;
        RecognitionModel.SelectedIndex = 1;
        CaptionContent.SelectedIndex = 2;
        if (Environment.GetEnvironmentVariable("VTOOL_BURN_TEST") == "1")
        {
            await BurnSmoke(folder, capture);
            return;
        }
        QueueCaptions(AddCaptions,new());
        QueueCaptions(AddCaptions,new());
        Check(queue.Count==2 && queue.All(t=>t.Job.Captions?.Text==CaptionText.Original), "batch dedupe");
        QueueCaptions(StartCaptions,new());
        for (int i=0; i<500 && running; i++) await Task.Delay(100);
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
        ResetCaptions(this,new());
        Check(CaptionSettings()==new CaptionOptions(),"reset");
        capture("ai-dark");
        File.WriteAllText(Path.Combine(folder,"result.txt"),"PASS local captions, queue, drafts, player, themes");
    }
}
