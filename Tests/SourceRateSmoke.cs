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
        Check(ReferenceLevel(1080,4000)=="26" && ReferenceLevel(1080,5200)=="22" &&
              ReferenceLevel(1080,8000)=="≤18" && ReferenceLevel(1080,1000)=="≥32","reference levels");
        Check(UseSourceRate && pages.Values.All(p=>p.Quality==AutoQuality),"new defaults");
        foreach(var page in Enum.GetValues<Mode>()) store.Save("page."+page,new PageOptions{Quality=1});
        LoadPages();
        Check(pages.Values.All(p=>p.Quality==AutoQuality),"migrate all");
        store.Save("page.Split",new PageOptions{Quality=0});
        LoadPages();
        Check(pages[Mode.Split].Quality==0,"preserve high quality");
        store.Save("page.Split",new PageOptions{Quality=1});
        LoadPages();
        Check(pages[Mode.Split].Quality==AutoQuality,"migrate standard");
        Nav.SelectedIndex=1;
        Check(Quality.SelectedIndex==0 && Quality.SelectedItem==sourceRateOption,"auto first");
        for(int i=0;i<4;i++)
        {
            Quality.SelectedIndex=i+1;
            Check(QualityId==i && SelectedQuality==new[]{18,22,28,32}[i],"preset mapping");
        }
        Quality.SelectedIndex=0;
        var wmv=Path.Combine(Path.GetDirectoryName(first.Path)!,"test.wmv");
        if(File.Exists(wmv))
        {
            await Import([wmv]);
            var sample=assets.Single(a=>a.Path==wmv);
            Files.SelectedItem=sample;
            Quality.BringIntoView();
            await Task.Delay(250);
            Check(sample.Source.Video.Kbps==0 && BitrateExample.Text==$"约{Processor.SourceKbps(sample.Source,sample.Bytes)}","WMV estimate");
            capture("wmv-rate");
            assets.Remove(sample);
            Files.SelectedItem=first;
        }
        foreach(var page in pages.Keys.ToArray()) pages[page]=pages[page] with {Quality=1};
        QualityId=1;
        SavePages();
        Nav.SelectedIndex=0;
        LoadPages();
        Check(pages.Values.All(p=>p.Quality==1),"remember explicit standard");
        var sizes=Sizes.Children.Cast<CheckBox>().ToDictionary(c=>(int)c.Tag);
        Check(sizes.Keys.SequenceEqual([0,2160,1440,1080,720,480]),"output height choices");
        int[] VisibleSizes() => sizes.Where(p=>p.Value.Visibility==System.Windows.Visibility.Visible).Select(p=>p.Key).ToArray();
        void Original(string label)
        {
            UpdateLayout();
            Check((string)sizes[0].Content==label,"expected "+label+" got "+sizes[0].Content);
            foreach(int height in VisibleSizes())
            {
                var box=sizes[height];
                Check(box.ActualWidth>=box.DesiredSize.Width-box.Margin.Left-box.Margin.Right-1,"size clipped "+height);
            }
        }
        foreach(int limit in new[]{4320,2160,1440,1080,900,720,480,360})
        {
            ApplyHeightLimit(limit);
            Check(VisibleSizes().SequenceEqual(sizes.Keys.Where(h=>h<limit)),"unique resolutions "+limit);
        }
        UpdateHeightChoices();
        foreach(int removed in new[]{4320,360,240,2160,1440,1080})
        foreach(int[] legacy in new int[][] { [removed], [removed,720] })
        {
            foreach(var page in Enum.GetValues<Mode>()) store.Save("page."+page,new PageOptions{Heights=legacy});
            LoadPages();
            foreach(int tab in new[]{0,1,2,3,0})
            {
                Nav.SelectedIndex=tab;
                Check(SelectedHeights().SequenceEqual([legacy.Length==1 ? 0 : 720]),"legacy heights "+mode);
            }
        }
        foreach(var page in Enum.GetValues<Mode>()) store.Save("page."+page,new PageOptions{Heights=[]});
        LoadPages();
        foreach(int tab in new[]{0,1,2,3})
        {
            Nav.SelectedIndex=tab;
            Check(SelectedHeights().SequenceEqual([0]),"empty settings "+mode);
            sizes[0].IsChecked=false;
            Check(sizes[0].IsChecked==true,"original cannot be empty "+mode);
            sizes[720].IsChecked=true;
            Check(VisibleSizes().SequenceEqual([0,720,480]),"1080p choices "+mode);
            Original("原始(1920×1080)");
            sizes[480].IsChecked=true;
            sizes[0].IsChecked=false;
            Check(SelectedHeights().SequenceEqual([720,480]),"multiple heights "+mode);
            sizes[480].IsChecked=false;
            Check(SelectedHeights().SequenceEqual([720]),"keep remaining height "+mode);
            sizes[720].IsChecked=false;
            Check(SelectedHeights().SequenceEqual([0]),"last height "+mode);
            sizes[720].IsChecked=true;
            sizes[0].IsChecked=false;
        }
        Nav.SelectedIndex=0;
        SavePages();
        ResetPage(this,new());
        LoadPages();
        foreach(int tab in new[]{1,2,3,0})
        {
            Nav.SelectedIndex=tab;
            Check(SelectedHeights().SequenceEqual([720]),"restore only 720p "+mode);
            ResetPage(this,new());
        }
        Nav.SelectedIndex=2;
        sizes[720].IsChecked=true;
        sizes[0].IsChecked=false;
        Crop.Text="0,0,600,480";
        Original("原始(600×480)");
        Check(SelectedHeights().SequenceEqual([0]) && sizes[480].Visibility==System.Windows.Visibility.Collapsed,"crop limit");
        Crop.Clear();
        Check(sizes[720].Visibility==System.Windows.Visibility.Visible,"restore crop height");
        await Import([Path.Combine(Path.GetDirectoryName(first.Path)!,"second.mp4")]);
        int batchLimit=assets.Min(a=>a.Source.Video.Height);
        Check(VisibleSizes().SequenceEqual([0,480]),"batch height");
        Nav.SelectedIndex=0;
        Files.SelectedItem=first;
        Original("原始(1920×1080)");
        Check(OriginalSizesHint.IsVisible && OriginalSizesHint.Text.Contains("1920×1080") &&
              OriginalSizesHint.Text.Contains("1280×720"),"visible mixed sizes");
        capture("mixed-first");
        Files.SelectedItem=assets[1];
        Original("原始(1280×720)");
        Check(OriginalSizesHint.IsVisible && VisibleSizes().SequenceEqual([0,480]),"batch after preview switch");
        Check(sizes[0].ToolTip is string tip && tip.Contains("1920×1080") && tip.Contains("1280×720"),"mixed dimensions");
        Nav.SelectedIndex=1;
        Files.SelectedItem=first;
        Original("原始(1920×1080)");
        Check(!OriginalSizesHint.IsVisible,"hide batch hint for single split");
        Check(VisibleSizes().SequenceEqual([0,720,480]),"selected source height");
        sizes[720].IsChecked=true;
        Files.SelectAll();
        Check(VisibleSizes().SequenceEqual([0,480]) && SelectedHeights().SequenceEqual([0]),"selected batch height");
        Output.Text=folder;
        foreach(int tab in new[]{0,2,3})
        {
            Nav.SelectedIndex=tab;
            ResetPage(this,new());
            Check(UseSourceRate && Quality.SelectedIndex==0 && Quality.IsEnabled,"reset "+mode);
            Enqueue(AddQueueButton,new());
            Check(queue.Count==(tab==3?1:2) && queue.All(e=>e.Job.Bitrate==Processor.SourceKbps(
                assets.Single(a=>a.Path==e.Job.Files[0]).Source,assets.Single(a=>a.Path==e.Job.Files[0]).Bytes)),"source jobs "+mode);
            var task=queue[0].Job with {Device="cpu"};
            var output=await processor.RunTask(task);
            if(tab==3) Original("原始(1280×720)");
            Check((await processor.Inspect(output.Single())).Video.Height<=
                (tab==3 ? batchLimit : first.Source.Video.Height),"output bound "+mode);
            try { Processor.CheckContainer(task with {Heights=[2160]},first.Source); throw new Exception("upscale allowed"); }
            catch(ArgumentException ex) when(ex.Message.Contains("分辨率")) {}
            queue.Clear();
        }
        Nav.SelectedIndex=1;
        ResetPage(this,new());
        foreach(var asset in assets)
        {
            Files.SelectedItem=asset;
            await Task.Delay(150);
            int kbps=Processor.SourceKbps(asset.Source,asset.Bytes);
            Check(UseSourceRate && sourceRateOption.Label==$"原片码率 · {ReferenceLevel(asset.Source.Video.Height,kbps)}" &&
                BitrateExample.Text==kbps.ToString() && Bitrate.Text=="","auto label");
            Bitrate.BringIntoView();
            await Task.Delay(120);
            capture(asset==first?"first-rate":"second-rate");
        }
        Files.UnselectAll();
        Original("原始");
        Check(sourceRateOption.Label=="原片码率","clear rate");
        Files.SelectAll();
        Check(UseSourceRate && RateHint.Text.Contains("原片视频码率"),"auto");
        Bitrate.Text="2100";
        Check(!UseSourceRate && !Quality.IsEnabled,"manual");
        Bitrate.Clear();SizeTarget.SelectedIndex=2;
        Check(!UseSourceRate && !Quality.IsEnabled,"size");
        SizeTarget.SelectedIndex=0;
        foreach(CheckBox c in Sizes.Children)c.IsChecked=(int)c.Tag is 0 or 480;
        Enqueue(AddQueueButton,new());
        Check(queue.Count==2 && queue.Select(e=>e.Job.Bitrate).Distinct().Count()==2 &&
              queue.All(e=>e.Job.Heights.SequenceEqual([0,480])),"batch");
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
