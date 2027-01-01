using System.IO;
using System.Windows;
using System.Windows.Controls;
using VideoEngine;

namespace Studio;

public partial class MainWindow
{
    async Task CropSmoke(string folder, Action<string> capture)
    {
        string marker=Path.Combine(folder,"crop-tests.txt");
        void Check(bool ok,string label)
        {
            if(!ok) throw new Exception(label+" · "+CropHint.Text);
            File.AppendAllText(marker,"PASS "+label+"\n");
        }
        var lastOutput=Path.Combine(folder,"上次输出 目录");
        if(File.Exists(marker))
        {
            for(int i=0;i<4;i++)
            {
                Nav.SelectedIndex=i;
                Check(Bitrate.Text=="" && QualityId==AutoQuality && Format.SelectedIndex==0 &&
                    Codec.SelectedIndex==0 && Fps.SelectedIndex==0 && SizeTarget.SelectedIndex==0 &&
                    SelectedHeight==0 && Fallback.IsChecked==true &&
                    AudioRule.SelectedIndex==0 && SubRule.SelectedIndex==0 && ExportName.Text=="" &&
                    preferredDevice=="auto" && !Fast.IsChecked.GetValueOrDefault(),"restore page "+i);
            }
            Check(Output.Text==lastOutput,"last output after restart");
            Check(queue.Single().Job.Crop=="40,60,640,360" && queue.Single().Job.Output==folder,"queue survives restart");
            Check(HlsSeconds.Text=="6" && Extra.Text=="" && Crop.Text=="","restart specific fields");
            return;
        }
        Check(Output.Text==Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),"VTool"),"default output");
        var a=assets.Single();
        Output.Text=folder;
        foreach (string invalid in new[]{"../x","CON","x:ads","a.","LPT1.txt"})
        {
            try { Processor.CheckOutputName(invalid); throw new Exception("accepted "+invalid); }
            catch (ArgumentException) { }
        }
        var second=Path.Combine(folder,"第二份.mp4");
        File.Copy(a.Path,second);
        assets.Add(new Asset(a.Source with {Path=second}));
        ExportName.Text="批量";
        CheckFiles(assets);
        SetMatchingTestOptions();
        Enqueue(AddQueueButton,new());
        Enqueue(AddQueueButton,new());
        Check(queue.Select(q=>q.Job.OutputName).SequenceEqual(new[]{"批量_001","批量_002"}),"batch names and dedup");
        Nav.SelectedIndex=3;
        Enqueue(AddQueueButton,new());
        var joined=(await processor.RunTask(queue.Last().Job with {Device="cpu"})).Single();
        Check(queue.Count==3 && Path.GetFileName(joined)=="bars_合成.mp4","joined default name");
        ClearQueueIfConfirmed(_=>true);
        assets.RemoveAt(1);
        for(int i=0;i<4;i++)
        {
            Nav.SelectedIndex=i;
            if(i==3) LayoutMode.SelectedIndex=8;
            Bitrate.Text=(1000+i).ToString();
            Check(NamePanel.IsVisible==(i!=1),"rename visibility "+i);
            if(i!=1) ExportName.Text="成品"+i;
            AudioRule.SelectedIndex=i;
            QualityId=i;
            Format.SelectedIndex=i;
            if(i==1) HlsSeconds.Text="9";
            if(i==3) Extra.Text="水印";
        }
        Nav.SelectedIndex=2;
        Start.Text=".25"; End.Text="2.75";
        Check(!CropDetails.IsVisible && CropRatio.Items.Count==7,"hidden advanced and presets");
        Play(this,new());await Task.Delay(600);
        await BeginCrop(true);
        UpdateLayout();
        Check(!player.IsPlaying && CropEditor.IsVisible && !View.IsVisible && Crop.Text=="40,60,640,360","auto rectangle "+Crop.Text);
        capture("auto");
        var before=CropEditor.Area;
        var small=a.Source.Video with {Width=320,Height=180};
        assets.Add(new Asset(a.Source with {Tracks=[small]}));
        CheckFiles(assets);
        SetMatchingTestOptions();
        await EnqueueVideo(false);
        Check(queue.Count==0 && Status.Text.Contains("320×180"),"reject entire mixed-size batch");
        assets.RemoveAt(1);
        Width=MinWidth;Height=MinHeight;ThemeClick(this,new());await Task.Delay(350);
        Check(CropEditor.Area==before && CropEditor.Picture.Width>0,"resize keeps source coordinates");
        capture("compact-crop");
        for(int i=1;i<=6;i++)
        {
            CropRatio.SelectedIndex=i;
            var r=CropEditor.Area;
            var ratio=new[]{0,1.5,16d/9,9d/16,1,4d/3,3d/4}[i];
            Check(Math.Abs((double)r.Width/r.Height-ratio)<.01 && CropArea.Parse(Crop.Text,a.Source.Video)==r,"ratio "+i);
        }
        CropRatio.SelectedIndex=0;
        Crop.Clear();
        Rect p=CropEditor.Picture;
        Point At(double x,double y)=>new(p.X+p.Width*x,p.Y+p.Height*y);
        var full=CropEditor.Area;
        var center=At(.5,.5);
        CropEditor.BeginDrag(center);
        CropEditor.Drag(center+new Vector(1,1));
        Check(CropEditor.Area==full && Crop.Text=="","ignore click jitter");
        Check(CropEditor.InputHitTest(At(-.02,.5))==null && CropEditor.InputHitTest(At(.5,-.02))==null,
            "ignore letterboxing");
        CropEditor.BeginDrag(At(.25,.25));CropEditor.Drag(At(.75,.75));
        Check(Crop.Text=="180,120,360,240","drag");
        CropEditor.BeginDrag(At(.25,.25)+new Vector(8,3));
        CropEditor.Drag(At(.25,.25)+new Vector(18,13));
        Check(CropEditor.Area.X>180 && CropEditor.Area.Width==360 && CropEditor.Area.Height==240,
            "outside corner moves without resizing");
        Crop.Clear();
        CropEditor.BeginDrag(At(.25,.25));CropEditor.Drag(At(.75,.75));
        CropEditor.BeginDrag(At(.5,.5));CropEditor.Drag(At(.95,.95));
        Check(Crop.Text=="360,240,360,240","bounded move");
        CropEditor.BeginDrag(At(.5,.5));CropEditor.Drag(At(.25,.25));
        Check(Crop.Text=="180,120,540,360","corner resize");
        ToggleAdvanced(this,new());
        Crop.Text="1,2,50,50";
        Enqueue(AddQueueButton,new());
        Check(queue.Count==0 && CropDetails.IsVisible,"reject odd coordinates");
        Crop.Text="40，60，640，360";
        Check(CropEditor.Area==before,"manual synchronization");
        ClearCrop(this,new());
        Check(Crop.Text=="" && Start.Text==".25" && End.Text=="2.75","clear only crop");
        ResetPage(this,new());
        Check(Start.Text=="0" && End.Text=="" && Crop.Text=="" && !CropDetails.IsVisible && Bitrate.Text=="" &&
            QualityId==AutoQuality && Format.SelectedIndex==0 && Output.Text==folder,"reset trim");
        await BeginCrop(true);
        EndCrop();
        ExportName.Text="自定义.mp4";
        Enqueue(AddQueueButton,new());
        Check(queue.Single().Job.Crop=="40,60,640,360","snapshot");
        var file=(await processor.RunTask(queue.Single().Job with {Device="cpu"})).Single();
        Check(Path.GetFileName(file)=="自定义.mp4","custom name");
        var src=await processor.Inspect(file);
        Check(src.Video.Width==640 && src.Video.Height==360,"real export");
        for(int i=0;i<4;i++)
        {
            Nav.SelectedIndex=i;
            if(i!=2) Check(Bitrate.Text==(1000+i).ToString() && QualityId==i &&
                AudioRule.SelectedIndex==i && Format.SelectedIndex==i,"untouched page "+i);
        }
        Check(HlsSeconds.Text=="9" && Extra.Text=="水印" && Crop.Text=="40,60,640,360","specific page fields");
        for(int i=0;i<4;i++)
        {
            Nav.SelectedIndex=i;
            Check(ExportName.Text==(i==1?"":i==2?"自定义.mp4":"成品"+i),"page name "+i);
            var buttons=new[]{ResetEncodeButton,ResetSliceButton,ResetTrimButton,ResetMixButton};
            Check(buttons.Count(b=>b.IsVisible)==1 && buttons[i].IsVisible,"only current page reset "+i);
            buttons[i].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(ExportName.Text=="" && Bitrate.Text=="" && QualityId==AutoQuality && AudioRule.SelectedIndex==0 && Format.SelectedIndex==0 &&
                assets.Count==1 && queue.Single().Job.Crop=="40,60,640,360","reset page "+i);
            if(i!=2) Bitrate.Text=(1000+i).ToString();
        }
        Check(HlsSeconds.Text=="6" && Extra.Text=="" && Crop.Text=="","reset specific fields");
        Nav.SelectedIndex=2;
        var incoming=BeginCrop(true);
        Files.SelectedIndex=-1;
        await incoming;
        Check(!CropEditor.IsVisible && cropRequest==null && Crop.Text=="","discard stale frame after deselection");
        Files.SelectedIndex=0;
        incoming=BeginCrop(true);
        Nav.SelectedIndex=0;
        await incoming;
        Check(!CropEditor.IsVisible && cropRequest==null && Crop.Text=="","discard stale frame on navigation");
        SaveSettings();
        Check(store.Load<string>("outputDirectory")==folder && pages.Keys.All(k=>store.Load<PageOptions>("page."+k)==null),
            "only output persisted");
        Output.Text="";
        SaveSettings();
        Check(store.Load<string>("outputDirectory")==folder,"empty input preserves last output");
        // Simulate both legacy layouts before the second cold start.
        foreach(var page in pages.Keys) store.Save("page."+page,new PageOptions{Quality=1,Rate="800",Device="cpu",Height=480});
        store.Save("prefs",new Job {Files=[],Output=folder,Bitrate=1234});
        store.Save("device","cpu");
        store.Save("targetPercent",50);
        Output.Text=Directory.CreateDirectory(lastOutput).FullName;
    }
}
