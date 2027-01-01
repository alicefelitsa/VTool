using System.IO;
using VideoEngine;

namespace Studio;

public partial class MainWindow
{
    async Task SelectionSmoke(string folder, Action<string> capture)
    {
        void Check(bool ok, string label)
        {
            if (!ok) throw new Exception($"Selection: {label}, {Status.Text}, {RateHint.Text}");
        }
        playTone = _ => {};
        var first = assets.Single();
        var file = Path.Combine(Path.GetDirectoryName(first.Path)!, "second.mp4");
        var path = Path.Combine(folder, "third.mp4");
        File.Copy(first.Path, path);
        ExportName.Text="A-only";
        Device.SelectedIndex=1;
        Format.SelectedIndex=1;
        Bitrate.Text="1234";
        Fallback.IsChecked=false;
        await Import([file, path]);
        Files.SelectedIndex=1;
        Check(UseSourceRate && Format.SelectedIndex==0 && Device.SelectedIndex==0 &&
            Fallback.IsChecked==true && ExportName.Text=="" && Bitrate.Text=="", "later import uses defaults");
        Files.SelectedItem=first;
        Check(ExportName.Text=="A-only" && Device.SelectedIndex==1 && Bitrate.Text=="1234", "A restored");
        ResetPage(this,new());
        var second = assets[1];
        var third = assets[2];
        Output.Text = folder;
        Check(!JobInputs().Any() && CheckAllFiles.IsChecked==false,"unchecked import");
        var initialWidth = Width;
        var initialHeight = Height;
        for (int i=3; i<100; i++) assets.Add(new Asset(first.Source));
        Files.SelectAll();
        foreach (var width in new[] { MinWidth, initialWidth })
        {
            Width=width;
            Height=MinHeight;
            await Task.Delay(150);
            CheckFiles([]);
            UpdateLayout();
            double listTop=Files.TranslatePoint(new(),AssetHeader).Y;
            CheckFiles(assets);
            UpdateLayout();
            double right=SliceCount.TranslatePoint(new(),AssetHeader).X + SliceCount.ActualWidth;
            Check(SyncOptions.IsVisible && SliceCount.Text.Contains("100") &&
                right < SyncOptions.TranslatePoint(new(),AssetHeader).X &&
                Files.TranslatePoint(new(),AssetHeader).Y==listTop,"single header row " + width);
            capture("header-"+width);
        }
        Height=initialHeight;
        Files.SelectedItem=first;
        CheckFiles([]);
        while (assets.Count>3) assets.RemoveAt(assets.Count-1);
        UpdateLayout();
        foreach (int tab in new[] { 0, 1, 2, 3, CaptionTab })
        {
            Nav.SelectedIndex = tab;
            if (tab == 3) LayoutMode.SelectedIndex = (int)Layout.Text;
            CheckFiles([]);
            async Task Submit()
            {
                if (tab == CaptionTab) await SubmitCaptions(AddCaptions);
                else Enqueue(AddQueueButton,new());
            }
            Check(!(tab == CaptionTab ? AddCaptions.IsEnabled || StartCaptions.IsEnabled :
                AddQueueButton.IsEnabled || StartButton.IsEnabled), "empty " + tab);
            await Submit();
            Check(queue.Count==0,"empty submission");
            Files.SelectedItem = second;
            CheckFiles([second]);
            Check(SliceCount.Text == "已勾选 1 / 3 项" && CheckAllFiles.IsChecked==null, "count " + tab);
            if (tab == 3) Extra.Text="Second";
            Files.SelectedItem=first;
            Check(JobInputs().Single()==second,"preview cannot change checked files");
            await Submit();
            Check(queue.Single().Job.Files.SequenceEqual([file]), "single " + tab);
            queue.Clear();
            Quality.SelectedIndex = 1;
            ExportName.Text="A";
            Format.SelectedIndex=1;
            if (tab == 1) { SliceType.SelectedIndex=1; Parameter.Text="3"; }
            if (tab == 2) { Start.Text="1"; End.Text="5"; Crop.Text="0,0,1500,800"; }
            if (tab == 3) Extra.Text="First";
            if (tab == CaptionTab) { CaptionFormat.SelectedIndex=2; RecognitionModel.SelectedIndex=2; }
            Files.SelectedItem=third;
            Check(UseSourceRate && ExportName.Text=="" && Format.SelectedIndex==0, "new file defaults " + tab);
            Quality.SelectedIndex=4;
            ExportName.Text="B";
            if (tab == 1) HlsSeconds.Text="2";
            if (tab == 2) End.Text="4";
            if (tab == 3) Extra.Text="Third";
            if (tab == CaptionTab) CaptionFormat.SelectedIndex=1;
            CheckFiles([third,first]);
            UpdateLayout();
            Check(SyncOptions.IsVisible && SyncOptions.IsEnabled && Equals(SyncOptions.Content,"应用到已勾选")
                && SyncOptions.ToolTip.ToString()!.Contains(third.Name),"batch header");
            Files.SelectedItem=first;
            Check(Quality.SelectedIndex==1 && Format.SelectedIndex==1 && ExportName.Text=="A","switch back "+tab);
            await Submit();
            Check(queue.Count==2 && queue.SelectMany(e=>e.Job.Files).SequenceEqual([first.Path,path]),"ordered "+tab);
            var a = queue[0].Job;
            var b = queue[1].Job;
            Check(a.Quality==18 && a.Format=="mkv" && (tab==CaptionTab || b.Quality==25 && b.Format=="mp4"),"independent "+tab);
            if (tab==0) Check(a.OutputName=="A" && b.OutputName=="B","names");
            if (tab==1) Check(a.Slice==Slice.Duration && a.Parameter=="3" && b.Slice==Slice.HlsTs && b.Parameter=="2","split");
            if (tab==2) Check(a.Start==1 && a.End==5 && a.Crop!="" && b.Crop=="" && b.End==4,"trim");
            if (tab==3) Check(a.Extra=="First" && b.Extra=="Third","watermark");
            if (tab==CaptionTab) Check(a.Captions is {Recognition:SpeechModel.Fusion,Output:CaptionOutput.Burn}
                && b.Captions?.Output==CaptionOutput.Soft,"speech");
            Check(SyncOptions.ToolTip.ToString()!.Contains(first.Name),"source tooltip");
            SyncOptions.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Check(queue[1].Job==b,"queued snapshot");
            queue.Clear();
            await Submit();
            Check(queue.Count==2 && queue.All(e=>e.Job.Quality==18 && e.Job.Format=="mkv"),"sync "+tab);
            queue.Clear();
            Files.SelectedItem=third;
            Check(Quality.SelectedIndex==1,"sync retained");
            Files.SelectedItem=second;
            Check(!SyncOptions.IsEnabled && UseSourceRate,"excluded "+tab);
            Files.SelectedItem=first;
            if(tab==2)
            {
                ToggleAllFiles(this,new());
                Check(CheckAllFiles.IsChecked==true,"select all");
                SyncSelected(this,new());
                Check(Status.Text.Contains("未同步") && EditorOptions(second).Crop=="","reject incompatible sync");
                ToggleAllFiles(this,new());
                Check(!JobInputs().Any(),"clear checks");
                CheckFiles([first,third]);
            }
            if (tab==3)
            {
                foreach (var layout in new[] { Layout.Join, Layout.Horizontal, Layout.Vertical })
                {
                    LayoutMode.SelectedIndex = (int)layout;
                    Check(!SyncOptions.IsVisible && JobInputs().Count==2,"group inputs");
                    Check(Estimate(first,"first").Seconds==first.Source.Duration*(layout==Layout.Join?2:1),"group time");
                    await Submit();
                    Check(queue.Single().Job.Files.SequenceEqual([first.Path, third.Path]),"group "+layout);
                    queue.Clear();
                }
            }
        }
        Nav.SelectedIndex=0;
        CheckFiles([first]);
        Files.SelectedItem=first;
        ResetPage(this,new());
        Enqueue(AddQueueButton,new());
        Files.SelectedItem=third;
        Check(Quality.SelectedIndex==1,"reset isolated");
        Files.SelectedItem=second;
        CheckFiles([second]);
        Enqueue(AddQueueButton,new());
        capture("selection");
        Enqueue(StartButton,new());
        for(int i=0; running && i<600; i++) await Task.Delay(100);
        Check(queue.Count==2 && queue[0].State=="等待中" && queue[1].State=="已完成" &&
            File.Exists(queue[1].Result) && queue[1].Job.Files.Single()==file,"start only checked");
    }
}
