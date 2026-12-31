using System.IO;
using System.Windows.Controls;
using VideoEngine;

namespace Studio;

public partial class MainWindow
{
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
        QueueCaptions(AddCaptions,new());
        Check(queue.Count==2,"enqueue");
        for (int i=0;i<assets.Count;i++)
        {
            var job=queue[i].Job;
            Check(job.Burn && !job.Fast && job.Audio=="all" && job.LimitToSource && job.Device=="auto" && job.Fallback &&
                job.Heights.SequenceEqual(new[]{0}) && job.Bitrate==Processor.SourceKbps(assets[i].Source,assets[i].Bytes),
                "per-file rate, resolution and audio");
        }
        QueueCaptions(StartCaptions,new());
        await Finish();
        Nav.SelectedIndex = CaptionTab;
        Check(!CueEditor.IsVisible && !CaptionOutputHint.Text.Contains("SRT") &&
            !CaptionFormat.Text.Contains("SRT"), "video only");
        Format.SelectedIndex = 3;
        Codec.SelectedIndex = 2;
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
