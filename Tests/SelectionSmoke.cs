using System.IO;
using VideoEngine;

namespace Studio;

public partial class MainWindow
{
    // Fixtures outside the chooser tests start with matching settings.
    void SetMatchingTestOptions()
    {
        if (Grouped) return;
        var settings = CapturePage();
        foreach (var item in JobInputs()) item.Settings[EditorKey] = settings;
    }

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
        // Check the actual row binding and tri-state header, independently of preview selection.
        Files.ScrollIntoView(second);
        UpdateLayout();
        var row = (System.Windows.Controls.ListBoxItem)Files.ItemContainerGenerator.ContainerFromItem(second);
        var presenter = (System.Windows.Controls.ContentPresenter)System.Windows.Media.VisualTreeHelper.GetChild(
            System.Windows.Media.VisualTreeHelper.GetChild(row,0),0);
        var box = (System.Windows.Controls.CheckBox)Files.ItemTemplate.FindName("IncludeFile",presenter);
        void Toggle(System.Windows.Controls.CheckBox item) =>
            ((System.Windows.Automation.Provider.IToggleProvider)new System.Windows.Automation.Peers.CheckBoxAutomationPeer(item)).Toggle();
        Toggle(box);
        Check(JobInputs().SequenceEqual([second]) && CheckAllFiles.IsChecked==null,"row click");
        Toggle(CheckAllFiles);
        Check(JobInputs().SequenceEqual(assets) && CheckAllFiles.IsChecked==true,"partial to all");
        Toggle(CheckAllFiles);
        Check(!JobInputs().Any() && box.IsChecked==false && !AddQueueButton.IsEnabled,"all to none");
        Files.SelectedItem=first;
        var missed = new List<string>();
        void Reject(PageOptions p, string reason)
        {
            try { PrepareJob(second, [first,second], p, null); missed.Add(reason); }
            catch (ArgumentException) { }
        }
        Reject(new() { Audio=5, AudioIds=[99] }, "audio");
        Reject(new() { External=Path.Combine(folder,"absent.srt") }, "external");
        Nav.SelectedIndex=1;
        Reject(new() { Prefix="bad/name" }, "prefix");
        Reject(new() { SliceType=1, SliceMode=(int)Slice.Chapter }, "empty chapters");
        Nav.SelectedIndex=3;
        foreach (var layout in new[] { Layout.Text, Layout.Audio, Layout.Intro, Layout.Pip, Layout.Watermark })
        {
            LayoutMode.SelectedIndex=(int)layout;
            Reject(new(),layout.ToString());
        }
        LayoutMode.SelectedIndex=(int)Layout.Join;
        Nav.SelectedIndex=0;
        Check(missed.Count==0,"invalid inputs accepted: "+string.Join(",",missed));
        var initialWidth = Width;
        var initialHeight = Height;
        for (int i=3; i<100; i++) assets.Add(new Asset(first.Source));
        Files.SelectAll();
        Quality.SelectedIndex=1;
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
            capture("header-"+width);
            Check(ApplyParameters.IsVisible && SliceCount.Text.Contains("100") &&
                right < ApplyParameters.TranslatePoint(new(),AssetHeader).X &&
                ApplyParameters.ActualWidth + 1 >= ApplyParameters.DesiredSize.Width - ApplyParameters.Margin.Right &&
                ApplyParameters.TranslatePoint(new(),AssetHeader).X+ApplyParameters.ActualWidth < AssetUp.TranslatePoint(new(),AssetHeader).X &&
                Files.TranslatePoint(new(),AssetHeader).Y==listTop,"single header row " + width);
        }
        Height=initialHeight;
        Files.SelectedItem=first;
        CheckFiles([]);
        while (assets.Count>3) assets.RemoveAt(assets.Count-1);
        UpdateLayout();
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        int prompts = 0, confirmations = 0, rejected = 0;
        double? confirmationHeight = null;
        string? error = null;
        bool confirmApply = false;
        void Apply(bool confirm)
        {
            confirmApply = confirm;
            ApplyParameters.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Check(error == null, error ?? "");
        }
        bool? share = false;
        bool start = false;
        string? expectedNotice = null;
        timer.Tick += (_,_) =>
        {
            var dialog = OwnedWindows.OfType<PromptDialog>().FirstOrDefault(d => d.IsVisible);
            if (dialog == null || dialog.Title=="任务未加入队列") return;
            try
            {
                if (expectedNotice != null)
                {
                    Check(dialog.HeightNotice.IsVisible && dialog.HeightNotice.Text.Contains(expectedNotice),"height notice");
                    CaptureWindow(dialog, Path.Combine(folder,$"mixed-{confirmations}-{prompts}.png"));
                }
                if (dialog.ApplyScope.IsVisible)
                {
                    confirmations++;
                    bool all = JobInputs().Count==assets.Count;
                    confirmationHeight ??= dialog.ActualHeight;
                    Check((dialog.HeightNotice.IsVisible ? dialog.ActualHeight<250 : dialog.ActualHeight==confirmationHeight && dialog.ActualHeight<210) &&
                        Equals(dialog.ApplyScope.Content,new PromptDialog.ParameterSource(previewAsset!.Name,previewAsset.Path,all)) &&
                        dialog.Details.Text=="将覆盖下列视频在本页的设置。已加入队列的任务不受影响。" &&
                        Equals(dialog.ConfirmButton.Content,"确认应用") && !dialog.ConfirmButton.IsDefault,"apply scope");
                    if (confirmations <= 3)
                        CaptureWindow(dialog, Path.Combine(folder,$"apply-{JobInputs().Count}.png"));
                    if (!confirmApply) dialog.DialogResult=false;
                    else dialog.ConfirmButton.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    return;
                }
                if (dialog.Title=="无法应用当前视频参数")
                {
                    rejected++;
                    Check(dialog.Details.Text.Contains(second.Name),"rejection source");
                    dialog.DialogResult=false;
                    return;
                }
                prompts++;
                Check(dialog.BatchOptions.IsVisible && dialog.UseIndividual.IsChecked == true &&
                    dialog.UseShared.IsChecked == false && dialog.ConfirmButton.IsDefault, "default " + dialog.Details.Text);
                Check(Equals(dialog.ConfirmButton.Content,start ? "开始处理" : "加入队列"), "submit label");
                var source = previewAsset?.Included == true ? previewAsset : JobInputs().First();
                bool allChecked = JobInputs().Count==assets.Count;
                string lead = allChecked ? "所有视频使用" : "已勾选的视频使用";
                Check(Equals(dialog.UseShared.Content,new PromptDialog.ParameterSource(source.Name,source.Path,allChecked)) &&
                    System.Windows.Automation.AutomationProperties.GetName(dialog.UseShared)==$"{lead} {source.Name} 的参数来设置。" &&
                    dialog.UseShared.ActualHeight <= dialog.UseIndividual.ActualHeight + 2 &&
                    dialog.UseShared.ActualWidth <= dialog.BatchOptions.ActualWidth + 1, "inline source");
                if (prompts<=2) CaptureWindow(dialog,Path.Combine(folder,$"choice-{prompts}.png"));
                if (share == null) { dialog.DialogResult = false; return; }
                if (share.Value)
                {
                    var peer = new System.Windows.Automation.Peers.RadioButtonAutomationPeer(dialog.UseShared);
                    ((System.Windows.Automation.Provider.ISelectionItemProvider)peer).Select();
                    Check(dialog.UseShared.IsChecked==true && dialog.UseIndividual.IsChecked==false,"radio selection");
                }
                dialog.ConfirmButton.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            }
            catch (Exception ex) { error = ex.Message; dialog.DialogResult = false; }
        };
        timer.Start();
        ResetPage(this,new());
        CheckFiles([first,second]);
        Check(!ApplyParameters.IsVisible,"same source presets");
        async Task CheckAction(bool visible, string edit)
        {
            await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.Background);
            Check(ApplyParameters.IsVisible==visible,edit);
        }
        ExportName.Text="Example";
        await CheckAction(true,"custom name");
        ExportName.Text="";
        await CheckAction(false,"clear custom name");
        Fallback.IsChecked=false;
        await CheckAction(true,"toggle");
        Fallback.IsChecked=true;
        await CheckAction(false,"restore toggle");
        Quality.SelectedIndex=1;
        await CheckAction(true,"quality changed");
        Apply(false);
        CheckFiles(assets);
        Apply(false);
        share=null;
        await EnqueueVideo(false);
        Check(error==null && prompts==1 && queue.Count==0,"cancel full scope "+error);
        share=false;
        for (int i=3; i<100; i++) assets.Add(new Asset(first.Source));
        CheckFiles(assets);
        Quality.SelectedIndex=1;
        Apply(true);
        Check(!ApplyParameters.IsVisible && confirmations==3 && assets.Skip(1).All(a=>EditorOptions(a).Quality==0) && queue.Count==0,
            "100 checked videos, 99 recipients, fixed dialog height");
        ResetPage(this,new());
        await CheckAction(true,"reset differs");
        Apply(true);
        CheckFiles([first,second]);
        while (assets.Count>3) assets.RemoveAt(assets.Count-1);
        await EnqueueVideo(false);
        Check(prompts==1 && queue.Count==2,"same presets on different sources "+error);
        queue.Clear();
        var sample = new PageOptions { Audio=5, AudioIds=[1,2], Rate="4200" };
        Check(BatchKey(sample).Equals(BatchKey(sample with { AudioIds=[1,2], Quality=3, Seconds="9" })) &&
            !BatchKey(sample).Equals(BatchKey(sample with { AudioIds=[1] })) &&
            !BatchKey(sample).Equals(BatchKey(sample with { Rate="4200.0" })), "active fields only");
        var split = new Job { Files=[first.Path], Output=folder, Mode=Mode.Split, Slice=Slice.HlsTs };
        Check(JobKey(split)==JobKey(split with { Parameter="00:00:06.0" }) &&
            JobKey(split)!=JobKey(split with { Parameter="7" }), "same duration, different spelling");
        var originalOnly = new CaptionOptions(Text:CaptionText.Original);
        var speech = new Job { Files=[first.Path], Output=folder, Captions=originalOnly };
        Check(JobKey(speech)==JobKey(speech with { Captions=originalOnly with { Target="en", JapaneseModel=false } }) &&
            JobKey(speech)!=JobKey(speech with { Captions=new CaptionOptions() }), "ignore inactive translation fields");
        second.Settings[EditorKey]=new PageOptions { Audio=5, AudioIds=[99] };
        await EnqueueVideo(false);
        Check(queue.Count==0 && Status.Text.Contains(second.Name) && submissionErrors.Single().Contains(second.Name+"\n"),
            "invalid off-screen audio blocks entire batch with file and reason");
        second.Settings.Remove(EditorKey);
        ExportName.Text=new string('x',230);
        second.Settings[EditorKey]=CapturePage();
        await EnqueueVideo(false);
        Check(queue.Count==0 && submissionErrors.Count==2 && submissionErrors.Last().Contains("自动编号"),"validate numbered output names");
        ExportName.Text="";
        second.Settings.Remove(EditorKey);
        Resolutions.Single(r=>(int)r.Tag==720).IsChecked=true;
        Quality.SelectedIndex=1;
        Apply(true);
        int synced=prompts;
        await EnqueueVideo(false);
        Files.SelectedItem=second;
        await CheckAction(false,"720p target displayed as original");
        await EnqueueVideo(false);
        Check(prompts==synced && queue.Count==2 && queue[0].Job.Heights.Single()==720 &&
            queue[1].Job.Heights.Single()==0,"preview cannot change jobs or trigger duplicate submission");
        queue.Clear();
        ResetPage(this,new());
        Files.SelectedItem=first;
        ResetPage(this,new());
        Nav.SelectedIndex=CaptionTab;
        ExistingMode.IsChecked=true;
        Files.SelectedItem=second;
        ExportName.Text="CON";
        int rejectedBefore=rejected;
        var beforeInvalid=EditorOptions(first);
        Apply(true);
        Check(rejected==rejectedBefore+1 && EditorOptions(first)==beforeInvalid,"existing burn output checked before applying");
        ExportName.Text="";
        GenerateMode.IsChecked=true;
        Files.SelectedItem=first;
        Nav.SelectedIndex=0;
        foreach (int tab in new[] { 0, 1, 2, 3, CaptionTab })
        {
            Nav.SelectedIndex = tab;
            if (tab == 3) LayoutMode.SelectedIndex = (int)Layout.Text;
            var hd = new PageOptions { Height=1080, Speech=new CaptionOptions(Output:CaptionOutput.Burn) };
            var adjusted = SharedOptions([first,second], first, hd, out var notice);
            Check(notice!=null && adjusted.All(p=>p.Height==0),"equal and smaller heights "+tab);
            var native = hd with { Height=0 };
            adjusted = SharedOptions([first,second], second, native, out notice);
            Check(notice!=null && adjusted[0].Height==720 && adjusted[1].Height==0,"native height cap "+tab);
            if (tab != 3)
            {
                var inactive = tab == CaptionTab ? native with { Speech=new() } : native with { Fast=true };
                adjusted = SharedOptions([first,second], second, inactive, out notice);
                Check(notice==null && adjusted.All(p=>p.Height==0),"inactive height "+tab);
            }
            if (tab == 2)
            {
                var cropped = SharedOptions([first], first, hd with { Height=720, Crop="0,0,640,480" }, out notice);
                Check(notice!=null && cropped.Single().Height==0,"cropped height limit");
            }
            CheckFiles([]);
            int before = prompts;
            async Task Submit()
            {
                if (tab == CaptionTab) await SubmitCaptions(start ? StartCaptions : AddCaptions);
                else await EnqueueVideo(start);
                Check(error == null, error ?? "");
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
            Check(!ApplyParameters.IsVisible && JobInputs().Single()==second,"preview cannot change checked files");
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
            Check(prompts==before,"no prompt for empty or single");
            Files.SelectedItem=first;
            Check(Quality.SelectedIndex==1 && Format.SelectedIndex==1 && ExportName.Text=="A","switch back "+tab);
            share=null;
            start=true;
            await Submit();
            Check(prompts==before+1 && queue.Count==0 && !running,"cancel start "+tab);
            start=false;
            share=false;
            await Submit();
            Check(prompts==before+2,"individual prompt");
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
            share=true;
            queue.Clear();
            await Submit();
            Check(prompts==before+3 && queue.Count==2 && queue.All(e=>e.Job.Quality==18 && e.Job.Format=="mkv"),"one-time share "+tab);
            if (tab==0) Check(queue[0].Job.OutputName=="A_001" && queue[1].Job.OutputName=="A_002","numbering");
            queue.Clear();
            Files.SelectedItem=third;
            Check(Quality.SelectedIndex==4,"one-time only");
            Files.SelectedItem=second;
            Check(UseSourceRate && ApplyParameters.IsVisible && !ApplyParameters.IsEnabled,"excluded "+tab);
            if (tab==0)
            {
                await Submit();
                Check(prompts==before+4 && queue.Count==2 && queue.All(e=>e.Job.Quality==18),"unchecked preview fallback");
                queue.Clear();
                Files.SelectedItem=third;
                await Submit();
                Check(queue.Count==2 && queue.All(e=>e.Job.Quality==25),"checked source is not first");
                queue.Clear();
                Files.SelectedItem=first;
                for (int i=0; !Fast.IsEnabled && i<100; i++) await Task.Delay(50);
                Check(Fast.IsEnabled, "copy available");
                Fast.IsChecked=true;
                third.CopyResults.Clear();
                var stale=Submit();
                Check(checkingCopies && !StartButton.IsEnabled,"checking shared copy");
                ExportName.Text="Changed";
                await stale;
                Check(queue.Count==0 && !checkingCopies,"edited during probe");
                ExportName.Text="A";
                third.CopyResults.Clear();
                stale=Submit();
                CheckFiles([first]);
                await stale;
                Check(queue.Count==0 && !checkingCopies,"unchecked during probe");
                CheckFiles([first,third]);
                third.CopyResults.Clear();
                await Submit();
                Check(queue.Count==2 && queue.All(e=>e.Job.Fast) && third.CopyResults.Count>0 &&
                    !EditorOptions(third).Fast, "one-time copy probe");
                queue.Clear();
                Fast.IsChecked=false;
            }
            Files.SelectedItem=first;
            if(tab==2)
            {
                ToggleAllFiles(this,new());
                Check(CheckAllFiles.IsChecked==true,"select all");
                Apply(true);
                Check(rejected==rejectedBefore+2 && EditorOptions(third).Crop=="" && EditorOptions(second).Crop=="","reject entire copy");
                await Submit();
                Check(queue.Count==0 && Status.Text.Contains(second.Name) && submissionErrors.Last().Contains(second.Name+"\n") &&
                    EditorOptions(second).Crop=="","reject incompatible share");
                ToggleAllFiles(this,new());
                Check(!JobInputs().Any(),"clear checks");
                CheckFiles([first,third]);
            }
            int originalPrompts = prompts;
            var excluded = EditorOptions(second);
            int priorConfirmations = confirmations;
            Check(ApplyParameters.IsEnabled && first.EditorLabel==System.Windows.Visibility.Visible,"apply enabled "+tab);
            Apply(false);
            Check(confirmations==priorConfirmations+1 && EditorOptions(third).Quality==3,"cancel apply "+tab);
            Apply(true);
            Check(!ApplyParameters.IsVisible && confirmations==priorConfirmations+2 && EditorOptions(second)==excluded && queue.Count==0,"apply targets "+tab);
            CheckFiles(assets);
            Check(ApplyParameters.IsVisible,"new checked video differs "+tab);
            CheckFiles([first,third]);
            Check(!ApplyParameters.IsVisible,"restore original selection "+tab);
            Files.SelectedItem=third;
            Check(Quality.SelectedIndex==1 && Format.SelectedIndex==1 && third.EditorLabel==System.Windows.Visibility.Visible &&
                first.EditorLabel==System.Windows.Visibility.Collapsed,"applied editor "+tab);
            await CheckAction(false,"switch to synchronized video "+tab);
            await Submit();
            Check(prompts==originalPrompts && queue.Count==2 && queue.All(e=>e.Job.Quality==18),"direct enqueue "+tab);
            Quality.SelectedIndex=4;
            await CheckAction(true,"new edit "+tab);
            share=null;
            await Submit();
            Check(prompts==originalPrompts+1 && queue.Count==2,"prompt after individual edit "+tab);
            Apply(true);
            Check(queue.All(e=>e.Job.Quality==18) && EditorOptions(first).Quality==3,"reverse copy keeps queued snapshots");
            queue.Clear();
            Files.SelectedItem=first;
            Quality.SelectedIndex=1;
            if (tab==3)
            {
                foreach (var layout in new[] { Layout.Join, Layout.Horizontal, Layout.Vertical })
                {
                    LayoutMode.SelectedIndex = (int)layout;
                    Check(!ApplyParameters.IsVisible && JobInputs().Count==2,"group inputs");
                    Check(Estimate(first,"first").Seconds==first.Source.Duration*(layout==Layout.Join?2:1),"group time");
                    await Submit();
                    Check(prompts==originalPrompts+1 && queue.Single().Job.Files.SequenceEqual([first.Path, third.Path]),"group "+layout);
                    queue.Clear();
                }
            }
        }
        Nav.SelectedIndex=0;
        Files.SelectedItem=first;
        CheckFiles([first,third]);
        int prior = prompts;
        start=true;
        share=true;
        Apply(true);
        await EnqueueVideo(true);
        for(int i=0; running && i<600; i++) await Task.Delay(100);
        Check(prompts==prior && queue.Count==2 && queue.All(e => e.State=="已完成" && File.Exists(e.Result)),
            "start shared "+error);
        queue.Clear();
        var smallPath = (await processor.RunTask(new Job {
            Files=[first.Path], Output=folder, Mode=Mode.Trim, Crop="0,0,640,480", End=4, Device="cpu"
        })).Single();
        await Import([smallPath]);
        var small = assets.Single(a => a.Path == smallPath);
        CheckFiles([first,small,third]);
        Files.SelectedItem=third;
        ResetPage(this,new());
        Resolutions.Single(r=>(int)r.Tag==720).IsChecked=true;
        Quality.SelectedIndex=1;
        var originalSmall=EditorOptions(small);
        expectedNotice="720p 时，1 个";
        start=false;
        share=false;
        await EnqueueVideo(false);
        Check(queue.Count==3 && queue.All(e=>e.Job.Heights.Single()==(e.Job.Files.Single()==third.Path?720:0)),
            "individual settings still independent "+error);
        queue.Clear();
        share=true;
        await EnqueueVideo(false);
        Check(queue.Count==3 && queue.All(e=>e.Job.Heights.Single()==(e.Job.Files.Single()==smallPath?0:720) &&
            e.Job.Quality==18 && e.Job.LimitToSource) && EditorOptions(small)==originalSmall,"mixed resolution share "+error);
        queue.Clear();
        start=true;
        await EnqueueVideo(true);
        for(int i=0; running && i<600; i++) await Task.Delay(100);
        Check(queue.Count==3 && queue.All(e=>e.State=="已完成"),"mixed resolution start "+error);
        foreach(var entry in queue)
        {
            var video=(await processor.Inspect(entry.Result)).Video;
            Check((video.Width,video.Height)==(entry.Job.Files.Single()==smallPath?(640,480):(1280,720)),"mixed output size");
        }
        queue.Clear();
        Nav.SelectedIndex=0;
        Apply(true);
        Check(EditorOptions(small).Height==0 && EditorOptions(first).Height==720,"apply per-file heights");
        Files.SelectedItem=small;
        await CheckAction(true,"smaller source can be chosen as a new cap");
        prior=prompts;
        start=false;
        await EnqueueVideo(false);
        Check(prompts==prior && queue.Count==3 && queue.All(e=>e.Job.Heights.Single()==
            (e.Job.Files.Single()==smallPath?0:720)),"re-submit while previewing small video");
        timer.Stop();
        queue.Clear();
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
        paused=true; // A paused “start all” must not pull unrelated tasks into an explicit start.
        queueScope=null;
        Enqueue(StartButton,new());
        for(int i=0; running && i<600; i++) await Task.Delay(100);
        Check(queue.Count==2 && queue[0].State=="等待中" && queue[1].State=="已完成" &&
            File.Exists(queue[1].Result) && queue[1].Job.Files.Single()==file,"start only checked");

        // An original-size reference caps only explicit sharing, not individual export.
        queue.Clear();
        Nav.SelectedIndex=0;
        Files.SelectedItem=third;
        ResetPage(this,new());
        Files.SelectedItem=small;
        ResetPage(this,new());
        CheckFiles([first,third,small]);
        await CheckAction(true,"original height alone can be shared");
        Quality.SelectedIndex=1;
        expectedNotice="2 个视频等比缩至 480p";
        start=false;
        timer.Start();
        share=false;
        await EnqueueVideo(false);
        Check(queue.Count==3 && queue.All(e=>e.Job.Heights.Single()==0),"individual originals");
        queue.Clear();
        share=true;
        await EnqueueVideo(false);
        Check(queue.Count==3 && queue.All(e=>e.Job.Quality==18 && e.Job.Heights.Single()==
            (e.Job.Files.Single()==smallPath?0:480)) && EditorOptions(first).Height==0,"480p original reference "+error);
        queue.Clear();
        Apply(true);
        await CheckAction(false,"480p already applied");
        Files.SelectedItem=first;
        Check(SelectedHeight==480 && Quality.SelectedIndex==1,"480p reference saved");
        prior=prompts;
        start=true;
        await EnqueueVideo(true);
        for(int i=0; running && i<600; i++) await Task.Delay(100);
        Check(prompts==prior && queue.Count==3 && queue.All(e=>e.State=="已完成"),"480p reference start "+error);
        foreach(var entry in queue)
        {
            var video=(await processor.Inspect(entry.Result)).Video;
            Check((video.Width,video.Height)==(entry.Job.Files.Single()==smallPath?(640,480):(854,480)),"480p reference output");
        }
        queue.Clear();
        Nav.SelectedIndex=0;
        var lowPath = (await processor.RunTask(new Job {
            Files=[first.Path], Output=folder, Mode=Mode.Trim, Crop="0,0,640,360", End=3, Device="cpu"
        })).Single();
        await Import([lowPath]);
        var low=assets.Single(a=>a.Path==lowPath);
        Files.SelectedItem=first;
        ResetPage(this,new());
        CheckFiles([first,small,low]);
        Files.SelectedItem=small;
        expectedNotice="1 个视频等比缩至 480p";
        Apply(true);
        Check(EditorOptions(first).Height==480 && EditorOptions(low).Height==0,"smaller original preserved");
        Files.SelectedItem=low;
        expectedNotice="2 个视频等比缩至 360p";
        Apply(true);
        Files.SelectedItem=first;
        Check(SelectedHeight==360 && Resolutions.Single(b=>b.IsChecked==true).IsVisible,"custom height displayed");
        Files.SelectedItem=low;
        Check(SelectedHeight==0 && !Resolutions.Any(r=>(int)r.Tag==360),"no custom preset on reference");
        Files.SelectedItem=small;
        Check(SelectedHeight==360,"custom height restored");
        prior=prompts;
        await EnqueueVideo(true);
        for(int i=0; running && i<600; i++) await Task.Delay(100);
        Check(prompts==prior && queue.Count==3 && queue.All(e=>e.State=="已完成"),"360p start "+error);
        foreach (var entry in queue)
        {
            var video=(await processor.Inspect(entry.Result)).Video;
            Check((video.Width,video.Height)==(entry.Job.Files.Single()==smallPath?(480,360):(640,360)),"360p reference output");
        }
        timer.Stop();
    }
}
