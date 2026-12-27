using System.IO;
using System.Windows.Controls;
using VideoEngine;

namespace Studio;
public partial class MainWindow
{
    async Task SourceRateSmoke(string folder,Action<string> capture)
    {
        void Check(bool ok,string message)
        {
            if(!ok)throw new Exception(message+" "+RateHint.Text);
        }
        var first=assets.Single();
        await Import([Path.Combine(Path.GetDirectoryName(first.Path)!,"second.mp4")]);
        Output.Text=folder;
        Nav.SelectedIndex=1;
        Files.SelectAll();
        Quality.SelectedIndex=4;
        Check(UseSourceRate && RateHint.Text.Contains("原片视频码率"),"auto");
        Bitrate.Text="2100";
        Check(!UseSourceRate && !Quality.IsEnabled,"manual");
        Bitrate.Clear();SizeTarget.SelectedIndex=2;
        Check(!UseSourceRate && !Quality.IsEnabled,"size");
        SizeTarget.SelectedIndex=0;
        foreach(CheckBox c in Sizes.Children)c.IsChecked=(int)c.Tag is 0 or 240;
        Enqueue(AddQueueButton,new());
        Check(queue.Count==2 && queue.Select(e=>e.Job.Bitrate).Distinct().Count()==2,"batch");
        foreach(var item in queue)
        {
            var asset=assets.Single(a=>a.Path==item.Job.Files[0]);
            Check(item.Job.ScaleSourceRate && item.Job.Bitrate==Math.Round(asset.Source.Video.Kbps),"video only");
        }
        var job=queue[0].Job with {Device="cpu"};
        var plan=Processor.PlanSplit(first.Source,first.Bytes,job.Slice,job.Format,job.Heights,job.Audio,22,job.Bitrate,0,false,true);
        Check(plan.Variants[0].Kbps==job.Bitrate && plan.Variants[1].Kbps<job.Bitrate,"ladder");
        var missing=first.Source with {Tracks=first.Source.Tracks.Select(t=>t.Type=="video"?t with {Kbps=0}:t).ToArray()};
        Check(Processor.SourceKbps(missing,first.Bytes)==Math.Round(first.Bytes*8d/first.Source.Duration/1000-first.Source.Audio.Sum(a=>a.Kbps)),"estimate");
        Nav.SelectedIndex=2;
        foreach(bool night in new[]{false,true})
        {
            if(dark!=night)ThemeClick(this,new());
            Width=MinWidth;Height=MinHeight;
            await Task.Delay(200);
            ToggleAdvanced(this,new());UpdateLayout();
            Check(CropDetails.IsVisible && AdvancedCrop.ActualWidth>=AdvancedCrop.DesiredSize.Width-7,"coordinates");
            capture(night?"crop-dark":"crop-light");
            ToggleAdvanced(this,new());
            Check(!CropDetails.IsVisible,"collapse");
        }
        Nav.SelectedIndex=1;
        Check(UseSourceRate,"restore");
        await processor.RunTask(job,null,CancellationToken.None);
    }
}
