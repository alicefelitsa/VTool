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
        Check(QualityPresets.ReferenceLevel(1080,4000)=="26" && QualityPresets.ReferenceLevel(1080,5200)=="22" &&
              QualityPresets.ReferenceLevel(1080,8000)=="≤18" && QualityPresets.ReferenceLevel(1080,1000)=="≥28","reference levels");
        Check(QualityPresets.ReferenceLevel(1080,3380)=="28" && Processor.ExampleKbps(1080,32)==2340,"last preset and legacy target");
        Check(QualityPresets.ReferenceLevel(1080,6500)=="20" && Processor.ExampleKbps(1080,20)==6500,"quality 20");
        Check(QualityPresets.ReferenceLevel(1080,4290)=="25" && Processor.ExampleKbps(1080,25)==4290,"quality 25");
        Check(UseSourceRate && pages.Values.All(p=>p.Quality==AutoQuality),"new defaults");
        Nav.SelectedIndex=1;
        Check(Quality.SelectedIndex==0 && Quality.SelectedItem==sourceRateOption,"auto first");
        int[] levels=[18,20,22,25,28];
        Check(Quality.Items.Count==levels.Length+1 && Quality.Items[4].ToString()=="均衡压缩 · 25","preset menu");
        for(int i=0;i<levels.Length;i++)
        {
            Quality.SelectedIndex=i+1;
            Check(QualityId==i && SelectedQuality==levels[i] && !UseSourceRate,"preset mapping");
        }
        Nav.SelectedIndex=0;
        Check(UseSourceRate,"independent defaults");
        Nav.SelectedIndex=1;
        Check(SelectedQuality==28 && !UseSourceRate,"last preset restore");
        Quality.SelectedIndex=4;
        foreach(int kind in new[]{1,0})
        {
            SliceType.SelectedIndex=kind;
            Check(SelectedQuality==25 && RateHint.Text.Contains("4290 kbps"),"split estimate "+kind);
        }
        Nav.SelectedIndex=CaptionTab;
        CaptionFormat.SelectedIndex=2;
        Quality.SelectedIndex=4;
        Output.Text=folder;
        await SubmitCaptions(AddCaptions);
        Check(queue.Single().Job is {Quality:25, Bitrate:0, Burn:true, Captions.Output:CaptionOutput.Burn},"AI burn preset");
        queue.Clear();
        Nav.SelectedIndex=1;
        Check(SelectedQuality==25,"split restore");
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
        QualityId=2;
        Nav.SelectedIndex=0;
        Check(first.Settings[(int)Mode.Split].Quality==2 && UseSourceRate,"remember explicit standard on split only");
        var sizes=Resolutions.ToDictionary(c=>(int)c.Tag);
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
        foreach(int tab in new[]{0,1,2,3})
        {
            Nav.SelectedIndex=tab;
            Check(SelectedHeight==0,"empty settings "+mode);
            sizes[720].IsChecked=true;
            Check(VisibleSizes().SequenceEqual([0,720,480]),"1080p choices "+mode);
            Original("原始(1920×1080)");
            foreach(int height in new[]{480,480,0,720})
            {
                sizes[height].IsChecked=true;
                Check(SelectedHeight==height && sizes.Values.Count(b=>b.IsChecked==true)==1,"single height "+mode);
            }
        }
        Nav.SelectedIndex=0;
        Check(SelectedHeight==720,"session heights");
        foreach(int tab in new[]{1,2,3,0})
        {
            Nav.SelectedIndex=tab;
            Check(SelectedHeight==720,"restore only 720p "+mode);
            ResetPage(this,new());
        }
        Nav.SelectedIndex=2;
        sizes[720].IsChecked=true;
        Crop.Text="0,0,600,480";
        Original("原始(600×480)");
        Output.Text=folder;
        Quality.SelectedIndex=2;
        Enqueue(AddQueueButton,new());
        Check(queue.Single().OutputText.Contains("输出 600×480") && queue.Single().Job.Quality==20,"crop snapshot");
        var trimmed=await processor.RunTask(queue.Single().Job with {Device="cpu"});
        Check((await processor.Inspect(trimmed.Single())).Video is {Width:600,Height:480},"crop actual");
        queue.Clear();
        Check(SelectedHeight==0 && sizes[480].Visibility==System.Windows.Visibility.Collapsed,"crop limit");
        Crop.Clear();
        Check(sizes[720].Visibility==System.Windows.Visibility.Visible,"restore crop height");
        await Import([Path.Combine(Path.GetDirectoryName(first.Path)!,"second.mp4")]);
        Check(VisibleSizes().SequenceEqual([0,720,480]),"ignore unselected height");
        CheckFiles(assets);
        Check(VisibleSizes().SequenceEqual([0,720,480]),"batch height");
        Nav.SelectedIndex=0;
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
        CheckFiles([first]);
        Original("原始(1920×1080)");
        Check(!OriginalSizesHint.IsVisible,"hide batch hint for single split");
        Check(VisibleSizes().SequenceEqual([0,720,480]),"selected source height");
        sizes[720].IsChecked=true;
        CheckFiles(assets);
        Check(VisibleSizes().SequenceEqual([0,720,480]) && SelectedHeight==720,"selected batch height");
        Output.Text=folder;
        foreach(int tab in new[]{0,2,3})
        {
            Nav.SelectedIndex=tab;
            ResetPage(this,new());
            Check(UseSourceRate && Quality.SelectedIndex==0 && Quality.IsEnabled && SelectedHeight==0,"reset "+mode);
            Quality.SelectedIndex=2;
            Check(SelectedQuality==20 && RateHint.Text.Contains("介于高画质"),"quality hint "+mode);
            Quality.SelectedIndex=4;
            Check(SelectedQuality==25 && RateHint.Text.Contains("均衡压缩"),"balanced hint "+mode);
            SetMatchingTestOptions();
            Enqueue(AddQueueButton,new());
            Check(queue.Count==(tab==3?1:2) && queue.All(e=>e.Job is {Quality:25, Bitrate:0} &&
                e.Settings.Contains("均衡压缩 25")),"balanced snapshot "+mode);
            queue.Clear();
            Quality.SelectedIndex=0;
            sizes[480].IsChecked=true;
            SetMatchingTestOptions();
            Enqueue(AddQueueButton,new());
            Check(queue.All(e=>e.Job.Heights.SequenceEqual([480])),"single resolution snapshot "+mode);
            Check(queue.Count==(tab==3?1:2) && queue.All(e=>e.Job.Bitrate==Processor.SourceKbps(
                assets.Single(a=>a.Path==e.Job.Files[0]).Source,assets.Single(a=>a.Path==e.Job.Files[0]).Bytes)),"source jobs "+mode);
            var task=queue[0].Job with {Device="cpu"};
            var output=await processor.RunTask(task);
            if(tab==3) Original("原始(1280×720)");
            var actual=(await processor.Inspect(output.Single())).Video;
            Check(actual.Height==480 && queue[0].OutputText.Contains($"输出 {actual.Width}×480"),"output height "+mode);
            if(tab==3) Check(queue[0].Sizes is {SourceHeight:1080,OriginalHeight:720},"compose canvas");
            else Check(queue[1].SourceText.Contains("原片 1280×720"),"per job dimensions");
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
            Check(UseSourceRate && sourceRateOption.Label==$"原片码率 · {QualityPresets.ReferenceLevel(asset.Source.Video.Height,kbps)}" &&
                BitrateExample.Text==kbps.ToString() && Bitrate.Text=="","auto label");
            Bitrate.BringIntoView();
            await Task.Delay(120);
            capture(asset==first?"first-rate":"second-rate");
        }
        CheckFiles([]);
        Files.UnselectAll();
        Original("原始");
        Check(sourceRateOption.Label=="原片码率","clear rate");
        Files.SelectedItem=first;
        CheckFiles(assets);
        Check(UseSourceRate && RateHint.Text.Contains("原片视频码率"),"auto");
        Bitrate.Text="2100";
        Check(!UseSourceRate && !Quality.IsEnabled,"manual");
        Bitrate.Clear();SizeTarget.SelectedIndex=2;
        Check(!UseSourceRate && !Quality.IsEnabled,"size");
        SizeTarget.SelectedIndex=0;
        sizes[480].IsChecked=true;
        SetMatchingTestOptions();
        Enqueue(AddQueueButton,new());
        Check(queue.Count==2 && queue.Select(e=>e.Job.Bitrate).Distinct().Count()==2 &&
              queue.All(e=>e.Job.Heights.SequenceEqual([480])),"batch");
        foreach(var item in queue)
        {
            var asset=assets.Single(a=>a.Path==item.Job.Files[0]);
            Check(!item.Job.ScaleSourceRate && item.Job.Bitrate==Math.Round(asset.Source.Video.Kbps),"video only");
        }
        var job=queue[0].Job with {Device="cpu"};
        var plan=Processor.PlanSplit(first.Source,first.Bytes,job.Slice,job.Format,job.Heights,job.Audio,22,job.Bitrate,0,false,job.ScaleSourceRate);
        Check(plan.Variants.Single().Kbps==job.Bitrate && plan.Variants.Single().Height==480,"single HLS output");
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
