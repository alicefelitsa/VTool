using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace Studio;
public partial class MainWindow
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool IsChild(nint parent, nint child);

    async Task TestStartupUpdate()
    {
        var next = new ReleaseUpdate(new Version(ReleaseUpdate.Current.Major + 1, 0, 0),
            "https://example.invalid/test.zip", new string('a', 64), 1024);
        foreach (var result in new ReleaseUpdate?[] { null, next with { Version = ReleaseUpdate.Current },
                     next with { Version = new Version(0, 0, 0) }, next with { Digest = null } })
        {
            await CheckStartupUpdate(_ => Task.FromResult(result));
            if (pendingUpdate != null || updateOpen) throw new Exception("启动检查不应提示更新");
        }
        await CheckStartupUpdate(_ => Task.FromException<ReleaseUpdate?>(new System.Net.Http.HttpRequestException()));
        if (pendingUpdate != null || updateOpen) throw new Exception("断网时应静默");

        await CheckStartupUpdate(_ => Task.FromResult<ReleaseUpdate?>(next));
        importsActive++;
        try { TryShowStartupUpdate(); }
        finally { importsActive--; }
        if (pendingUpdate != next) throw new Exception("导入期间应延后更新提示");
        bool shown = false;
        var close = Dispatcher.InvokeAsync(() =>
        {
            var dialog = OwnedWindows.OfType<UpdateDialog>().SingleOrDefault();
            if (dialog == null) return;
            shown = dialog.Heading.Text == $"发现新版本 {next.Version}" &&
                Equals(dialog.ActionButton.Content, "更新并重启") && dialog.Back.IsVisible;
            dialog.Close();
        }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        TryShowStartupUpdate();
        await close;
        if (!shown || pendingUpdate != null || updateOpen) throw new Exception("新版本提示或稍后关闭异常");

        var response = new TaskCompletionSource<ReleaseUpdate?>();
        var check = CheckStartupUpdate(_ => response.Task);
        manualCheckStarted = true;
        response.SetResult(next);
        await check;
        manualCheckStarted = false;
        if (pendingUpdate != null) throw new Exception("手动检查后不应重复提示");
    }

    async Task TestDecoderButton(string folder)
    {
        var marker=Path.Combine(folder,"decoder.txt");
        if(File.Exists(marker))
        {
            if(ForceSoftware.IsChecked != true)throw new Exception("重启未恢复软解");
            File.AppendAllText(marker,"PASS restart\n");
            return;
        }
        if(ForceSoftware.IsChecked!=false || PlayerPanel.ContextMenu!=null || !Equals(ForceSoftware.Content,"硬解"))
            throw new Exception("解码默认值异常");
        var device=Device.SelectedIndex;
        async Task Toggle()
        {
            bool wasSoft=ForceSoftware.IsChecked==true;
            var peer=new System.Windows.Automation.Peers.ToggleButtonAutomationPeer(ForceSoftware);
            ((System.Windows.Automation.Provider.IToggleProvider)peer).Toggle();
            await Task.Delay(250);
            if(!ForceSoftware.IsVisible || !Equals(ForceSoftware.Content,wasSoft?"硬解":"软解"))
                throw new Exception("解码按钮文字异常");
            if(device!=Device.SelectedIndex)throw new Exception("意外改变导出设备");
        }
        await Toggle();
        if(!Cover.IsVisible || ForceSoftware.IsChecked != true || View.IsVisible)throw new Exception("封面切换误播放");
        Seek.Value=1;CommitSeek();await Task.Delay(950);
        if(player.EnableHardwareDecoding || !View.IsVisible)throw new Exception("软解启动异常");
        ThemeClick(this,new());
        await Toggle();await Task.Delay(800);
        if(!player.EnableHardwareDecoding || player.IsPlaying || Math.Abs(player.Time-1000)>250)
            throw new Exception($"暂停切换失败 {player.Time}");
        Play(this,new());await Task.Delay(400);
        await Toggle();await Task.Delay(500);
        if(!player.IsPlaying || player.EnableHardwareDecoding || player.Time<900)
            throw new Exception($"播放中切换失败 {player.Time}");
        File.WriteAllText(marker,"PASS default, cover, paused, playing, themes, export device\n");
    }

    void ResetOptions(object sender,RoutedEventArgs e)
    {
        ResetPage(sender,e);
    }

    static void CaptureWindow(Window window, string path, double scale = 1)
    {
        window.UpdateLayout();
        var bmp=new RenderTargetBitmap((int)Math.Round(window.ActualWidth*scale),
            (int)Math.Round(window.ActualHeight*scale),96*scale,96*scale,PixelFormats.Pbgra32);
        bmp.Render(window);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bmp));
        using var f=File.Create(path);png.Save(f);
    }

    readonly List<string> submissionErrors = new();

    partial void HookSmoke(){
        // Dismiss real validation notices so negative tests can inspect the message and continue.
        EventManager.RegisterClassHandler(typeof(PromptDialog), LoadedEvent, new RoutedEventHandler((sender, _) =>
        {
            if (sender is not PromptDialog { Title: "任务未加入队列" } dialog) return;
            submissionErrors.Add(dialog.Details.Text);
            dialog.Dispatcher.BeginInvoke(() =>
            {
                if (submissionErrors.Count == 1) CaptureWindow(dialog,Path.Combine(Storage.Home,"blocked.png"));
                dialog.ConfirmButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            });
        }));
        Loaded+=async(_,_)=>{
            string folder=Storage.Home;
            void Capture(string name) => CaptureWindow(this,Path.Combine(folder,name+".png"));
            try{
                if (Environment.GetEnvironmentVariable("VTOOL_TASK_PAGE_TEST") is string samples)
                {
                    await TaskPageSmoke(samples,folder);
                    File.WriteAllText(Path.Combine(folder,"result.txt"),"PASS task page, batch, queue drop, HLS and submission guards");
                    Close();
                    return;
                }
                if (Environment.GetEnvironmentVariable("VTOOL_IMPORT_TEST") == "1")
                {
                    await ImportSmoke(folder);
                    File.WriteAllText(Path.Combine(folder,"result.txt"),"PASS import, AAC recovery, preview and failure notice");
                    Close();
                    return;
                }
                if(Environment.GetEnvironmentVariable("VTOOL_SHORTCUT_TEST")=="1")
                {
                    await Task.Run(()=>TestShortcut(folder));
                    File.WriteAllText(Path.Combine(folder,"result.txt"),"PASS desktop shortcut");
                    Close();
                    return;
                }
                if(Environment.GetEnvironmentVariable("VTOOL_TEST_ARCHIVE") is string zip)
                {
                    await UpdateSmoke(zip,folder);
                    Close();
                    return;
                }
                for(int i=0;i<200&&(!Device.IsEnabled||assets.Count==0);i++)await Task.Delay(100);
                await Task.Delay(900);
                if(assets.Count==0)throw new Exception("导入失败");
                for(int i=0;i<100 && CoverImage.Source==null;i++)await Task.Delay(100);
                if(CoverImage.Source==null || !Cover.IsVisible || View.IsVisible || player.Media!=null || Seek.Value!=0)
                    throw new Exception("默认封面或初始播放位置异常");
                if(Icon is not BitmapFrame frame || frame.Decoder?.Frames.Count < 8)
                    throw new Exception("窗口未加载多尺寸 VTool 图标");
                if(Environment.GetEnvironmentVariable("VTOOL_SELECTION_TEST")!="1") CheckFiles(assets);
                if(Environment.GetEnvironmentVariable("VTOOL_WMV_TEST")=="1")
                {
                    var source=assets.Single().Source;
                    Output.Text=folder;
                    async Task WaitProbe()
                    {
                        for(int i=0;i<200 && probingCopy;i++) await Task.Delay(50);
                        if(probingCopy) throw new Exception("probe timeout");
                    }
                    await WaitProbe();
                    if(Fast.IsVisible || !CopyStatus.IsVisible || !CopyStatus.Text.Contains("MKV") ||
                        !CopyStatus.Text.Contains(source.Video.Codec.ToUpperInvariant()) || !CopyStatus.Text.Contains("WMAV2"))
                        throw new Exception("missing copy warning "+CopyStatus.Text);
                    var mixed=source with {Tracks=source.Tracks.Select(t=>t.Type=="video"?t with {Codec="h264"}:t).ToArray()};
                    var testJob=new VideoEngine.Job{Files=[source.Path],Output=folder,Fast=true,Audio=""};
                    VideoEngine.Processor.CheckContainer(testJob,mixed);
                    try { VideoEngine.Processor.CheckContainer(testJob with {Audio="first"},mixed); throw new Exception("WMA accepted"); }
                    catch(ArgumentException e) when(e.Message.Contains("WMAV2")) {}
                    Format.SelectedIndex=1;
                    await WaitProbe();
                    if(!Fast.IsVisible || CopyStatus.IsVisible || CopyFormat.SelectedIndex!=1) throw new Exception("MKV warning "+CopyStatus.Text);
                    Fast.IsChecked=true;
                    RefreshOptions();
                    CopyFormat.SelectedIndex=0;
                    await WaitProbe();
                    Enqueue(AddQueueButton,new());
                    Enqueue(StartButton,new());
                    if(Fast.IsVisible || !DisableCopy.IsVisible || queue.Count!=0 || !Status.Text.Contains("MKV")) throw new Exception("invalid job accepted");
                    CopyFormat.SelectedIndex=1;
                    await WaitProbe();
                    Enqueue(AddQueueButton,new());
                    await processor.RunTask(queue.Single().Job);
                    Fast.IsChecked=false;
                    Format.SelectedIndex=0;
                    RefreshOptions();
                    Enqueue(AddQueueButton,new());
                    var outputs=await processor.RunTask(queue[1].Job);
                    async Task RunNewJob()
                    {
                        int count=queue.Count;
                        Enqueue(AddQueueButton,new());
                        if(queue.Count!=count+1 || queue.Last().Job.Fast) throw new Exception("encode "+mode);
                        await processor.RunTask(queue.Last().Job);
                    }
                    foreach(int tab in new[]{2,1})
                    {
                        Nav.SelectedIndex=tab;
                        Files.SelectAll();
                        if(tab==1)
                        {
                            if(Fast.Visibility!=Visibility.Collapsed || Fast.IsEnabled) throw new Exception("WMV HLS direct");
                            await RunNewJob();
                            SliceType.SelectedIndex=1;
                        }
                        await WaitProbe();
                        if(Fast.IsVisible) throw new Exception("WMV MP4 "+mode);
                        await RunNewJob();
                        Format.SelectedIndex=1;
                        await WaitProbe();
                        if(!Fast.IsVisible) throw new Exception("WMV MKV "+mode);
                        Format.SelectedIndex=0;
                    }
                    Nav.SelectedIndex=0;
                    await Import(outputs);
                    CheckFiles(assets);
                    Nav.SelectedIndex=3;
                    if(Fast.IsVisible || Fast.IsChecked==true) throw new Exception("compose copy");
                    await RunNewJob();
                    Nav.SelectedIndex=0;
                    await WaitProbe();
                    if(Fast.IsVisible || !CopyStatus.Text.Contains(source.Video.Codec.ToUpperInvariant())) throw new Exception("mixed batch");
                    assets.RemoveAt(0);
                    Files.SelectedIndex=0;
                    await WaitProbe();
                    if(!Fast.IsVisible || CopyStatus.IsVisible) throw new Exception("compatible MP4");
                    Nav.SelectedIndex=2;
                    await WaitProbe();
                    if(!Fast.IsVisible) throw new Exception("trim copy");
                    Crop.Text="0,0,100,100";
                    if(Fast.IsVisible) throw new Exception("crop copy");
                    Crop.Text="";
                    Nav.SelectedIndex=1;
                    SliceType.SelectedIndex=1;
                    Files.SelectAll();
                    await WaitProbe();
                    if(!Fast.IsVisible) throw new Exception("ordinary split copy");
                    SliceType.SelectedIndex=0;
                    if(!Fast.IsVisible || !Fast.IsEnabled) throw new Exception("HLS direct");
                    Nav.SelectedIndex=0;
                    assets.Clear();
                    if(Fast.IsVisible) throw new Exception("empty list");
                    File.WriteAllText(Path.Combine(folder,"result.txt"),"PASS copy warning, audio selection, MKV copy, MP4 encode");
                    Close();return;
                }
                if(Environment.GetEnvironmentVariable("VTOOL_CAPTION_TEST")!=null){
                    await CaptionSmoke(folder,Capture);
                    Close();return;
                }
                if(Environment.GetEnvironmentVariable("VTOOL_CODEC_TEST")=="1"){
                    void VerifyCodecs(string expected)
                    {
                        UpdateLayout();
                        if(SourceCodecs.Text!=expected || SourceCodecs.IsVisible!=(expected!="") ||
                            expected!="" && (SourceCodecs.ActualWidth<SourceCodecs.DesiredSize.Width-13 || Status.ActualWidth<50))
                            throw new Exception($"编码栏异常 {SourceCodecs.Text} / {expected}");
                    }
                    var root=Path.GetDirectoryName(assets.Single().Path)!;
                    await Import([Path.Combine(root,"multi.mkv"),Path.Combine(root,"silent.mp4")]);
                    for(int i=0;i<4;i++){
                        Nav.SelectedIndex=i;
                        Files.SelectedIndex=0;
                        VerifyCodecs("视频 H.264  ·  音频 AAC");
                        Files.SelectedIndex=1;
                        VerifyCodecs("视频 H.265  ·  音频 AAC / MP3");
                        if(SourceCodecs.ToolTip is not string tip || !tip.Contains("音轨 3  AAC"))
                            throw new Exception("缺少音轨明细");
                        Files.SelectedIndex=2;
                        VerifyCodecs("视频 MPEG-4  ·  音频 无音轨");
                    }
                    Width=MinWidth;Height=MinHeight;
                    Files.SelectedIndex=1;
                    foreach(bool night in new[]{false,true}){
                        if(dark!=night) ThemeClick(this,new());
                        await Task.Delay(250);
                        VerifyCodecs("视频 H.265  ·  音频 AAC / MP3");
                        Capture(night?"dark":"light");
                    }
                    assets.Clear();
                    VerifyCodecs("");
                    File.WriteAllText(Path.Combine(folder,"result.txt"),"PASS codecs");
                    Close();return;
                }
                if(Environment.GetEnvironmentVariable("VTOOL_SELECTION_TEST")=="1"){
                    await SelectionSmoke(folder,Capture);
                    File.WriteAllText(Path.Combine(folder,"result.txt"),"PASS selected jobs");
                    Close();return;
                }
                if(Environment.GetEnvironmentVariable("VTOOL_RATE_TEST")=="1"){
                    await SourceRateSmoke(folder,Capture);
                    File.WriteAllText(Path.Combine(folder,"result.txt"),"PASS source rate and crop controls");
                    Close();return;
                }
                if(Environment.GetEnvironmentVariable("VTOOL_QUEUE_LAYOUT_TEST")=="1"){
                    await QueueLayoutSmoke(name => CaptureWindow(this, Path.Combine(folder,name+".png"),
                        System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX));
                    File.WriteAllText(Path.Combine(folder,"result.txt"),"PASS compact queue layout");
                    Close();return;
                }
                if(Environment.GetEnvironmentVariable("VTOOL_QUEUE_APPEND_TEST")=="1"){
                    await QueueAppendSmoke(folder,Capture);
                    Close();return;
                }
                if(Environment.GetEnvironmentVariable("VTOOL_QUEUE_PREVIEW_TEST")=="1"){
                    var failures=new List<string>();
                    void Verify(bool ok,string message) { if(!ok) failures.Add(message); }
                    async Task WaitUntil(Func<bool> ready) {
                        for(int i=0;i<180 && !ready();i++) await Task.Delay(50);
                        if(!ready()) throw new Exception("等待超时 "+player.State+" "+player.Time);
                    }
                    Volume.Value=0;
                    Seek.Value=Seek.Maximum-1.5;
                    Verify(Press(Files,Key.Space),"选中素材后空格启动未处理");
                    await WaitUntil(()=>player.State==LibVLCSharp.Shared.VLCState.Ended);
                    Verify(Press(Seek,Key.Space),"空格重播未处理");
                    await Task.Delay(850);
                    Verify(player.IsPlaying && player.Time<2000,"从中间播放结束后重播没回到开头 "+player.Time);
                    Verify(Press(ResetEncodeButton,Key.Space),"点击设置区后空格暂停未处理");
                    await WaitUntil(()=>player.State==LibVLCSharp.Shared.VLCState.Paused);
                    long position=player.Time;
                    Verify(Press(Seek,Key.Space,true),"未拦截空格长按");
                    await Task.Delay(350);
                    Verify(!player.IsPlaying && Math.Abs(player.Time-position)<100,"长按空格重复切换");
                    Verify(!Press(ExportName,Key.Space),"空格抢占输入");
                    Press(ExportName,Key.Tab);
                    Verify(!Press(Files,Key.Space) && !Press(Format,Key.Space),"空格抢占 Tab 导航");
                    var sideItem=(ListBoxItem)Nav.Items[3];
                    sideItem.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,0,MouseButton.Left)
                        { RoutedEvent=Mouse.PreviewMouseDownEvent });
                    Nav.SelectedIndex=3;
                    Verify(Press(sideItem,Key.Up) && Volume.Value==5 && Nav.SelectedIndex==3,"侧栏抢占音量增加");
                    Verify(Press(sideItem,Key.Down) && Volume.Value==0 && Nav.SelectedIndex==3,"侧栏抢占音量减少");
                    Verify(Press(sideItem,Key.Space),"侧栏焦点下空格继续未处理");
                    await WaitUntil(()=>player.IsPlaying && player.Time>position+250);
                    Nav.SelectedIndex=0;
                    await WaitUntil(()=>player.State==LibVLCSharp.Shared.VLCState.Ended);
                    Seek.Value=1; CommitSeek();
                    await Task.Delay(900);
                    Verify(player.State==LibVLCSharp.Shared.VLCState.Paused && Math.Abs(player.Time-1000)<250,"结束后定位失败");
                    Verify(Time(90061)=="25:01:01","长视频时长回绕");
                    bool Press(UIElement control,Key key,bool repeat=false)
                    {
                        control.Focus();
                        var args=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(this),0,key)
                            { RoutedEvent=Keyboard.PreviewKeyDownEvent };
                        if(repeat) typeof(KeyEventArgs).GetMethod("SetRepeat",
                            System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.Invoke(args,[true]);
                        control.RaiseEvent(args);
                        return args.Handled;
                    }
                    Verify(Press(Files,Key.Up) && Volume.Value==5,"素材列表焦点下音量增加失败");
                    Verify(Press(PlayButton,Key.Down) && Volume.Value==0,"方向键音量减少失败");
                    Verify(Press(PlayButton,Key.Left) && Seek.Value==0,"快退下限失败");
                    Verify(Press(PlayButton,Key.Right) && Seek.Value==5,"快进失败");
                    await Task.Delay(900);
                    Verify(Math.Abs(player.Time-5000)<300 && !player.IsPlaying,"暂停定位异常 "+player.Time);
                    Verify(!Press(ExportName,Key.Left),"方向键抢占输入");
                    void MouseOn(UIElement target) => target.RaiseEvent(new MouseButtonEventArgs(
                        Mouse.PrimaryDevice,0,MouseButton.Left){RoutedEvent=Mouse.PreviewMouseDownEvent});
                    void Navigate(UIElement control,Key key)
                    {
                        if (!Press(control,key))
                            control.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(this),0,key)
                                { RoutedEvent=Keyboard.KeyDownEvent });
                    }
                    Key[] shortcuts=[Key.Space,Key.Left,Key.Right,Key.Up,Key.Down];
                    foreach(var field in new[]{ExportName,Output,Bitrate})
                    {
                        MouseOn(field);
                        Verify(field.Focus() && field.IsKeyboardFocusWithin,field.Name+" 未获得输入焦点");
                        foreach(var key in shortcuts)
                            Verify(!Press(field,key),$"{field.Name} 输入被播放器抢占 {key}");
                    }
                    MouseOn(Format);
                    Verify(StartsControlNavigation(Key.Down,ModifierKeys.Shift,true,false) &&
                        StartsControlNavigation(Key.A,ModifierKeys.Control,true,false) &&
                        StartsControlNavigation(Key.Down,ModifierKeys.Alt,false,true) &&
                        !StartsControlNavigation(Key.Down,ModifierKeys.None,true,false),"组合键导航冲突");
                    Press(Format,Key.F4);
                    Format.IsDropDownOpen=true;
                    await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    foreach(var key in shortcuts) Verify(!Press(Format,key),"抢占下拉菜单 "+key);
                    Format.IsDropDownOpen=false;
                    await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    int oldFormat=Format.SelectedIndex;
                    Navigate(Format,Key.Down);
                    Verify(Format.SelectedIndex==oldFormat+1 && Volume.Value==0,$"格式切换 {oldFormat} -> {Format.SelectedIndex}, 音量 {Volume.Value}");
                    Format.SelectedIndex=oldFormat;
                    MouseOn(Format);
                    Verify(Press(Format,Key.Down),"鼠标收起下拉框后快捷键未恢复");
                    var second=Path.Combine(folder,"second.mp4");
                    File.Copy(assets[0].Path,second);
                    await Import([second]);
                    Files.SelectAll();
                    UpdateLayout();
                    var row=(ListBoxItem)Files.ItemContainerGenerator.ContainerFromIndex(0);
                    MouseOn(row);
                    Verify(Press(row,Key.Up) && Volume.Value==5 && Files.SelectedItems.Count==2,"鼠标多选误切换素材");
                    Navigate(row,Key.End);
                    Verify(Files.SelectedIndex==1 && Files.SelectedItems.Count==1,"End 未定位到末项");
                    Navigate((ListBoxItem)Files.ItemContainerGenerator.ContainerFromIndex(1),Key.Up);
                    Verify(Files.SelectedIndex==0 && Volume.Value==5 && !Press(row,Key.Space),"键盘选择素材时播放器误触");
                    MouseOn(row);
                    Verify(Press(row,Key.Down) && Volume.Value==0,"鼠标选中后快捷键未恢复");
                    Press(Format,Key.Tab);
                    Verify(!Press(Files,Key.Up),"方向键抢占 Tab 导航");
                    Verify(!Press((ListBoxItem)Nav.Items[0],Key.Down),"侧栏 Tab 导航被阻止");
                    void Activate(UIElement control)
                    {
                        Navigate(control,Key.Space);
                        control.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(this),0,Key.Space)
                            { RoutedEvent=Keyboard.KeyUpEvent });
                    }
                    bool? fallback=Fallback.IsChecked;
                    Activate(Fallback);
                    Verify(Fallback.IsChecked!=fallback,"Tab 复选框未切换");
                    Activate(Fallback);
                    Verify(Fallback.IsChecked==fallback,"Tab 复选框未恢复");
                    Volume.Value=5;
                    double oldPosition=Seek.Value;
                    Navigate(Volume,Key.Right);
                    Verify(Volume.Value>5 && Seek.Value==oldPosition,"Tab 音量条右键误快进");
                    Navigate(Volume,Key.Left);
                    Navigate(Seek,Key.Up);
                    Verify(Seek.Value>oldPosition && Volume.Value==5,"Tab 进度条上键误调音量");
                    Navigate(Seek,Key.Down);
                    Activate(MuteButton);
                    Verify(muted,"Tab 静音按钮被空格抢占");
                    Activate(MuteButton);
                    Verify(!muted,"取消静音失败");
                    bool? soft=ForceSoftware.IsChecked;
                    Activate(ForceSoftware);
                    Verify(ForceSoftware.IsChecked!=soft,"Tab 解码按钮被空格抢占");
                    Activate(ForceSoftware);
                    MouseOn(Fallback);
                    Volume.Value=5;
                    if(!muted) ToggleMute(this,new());
                    Verify(Press(Volume,Key.Down) && muted && Volume.Value==5,"静音下降丢失原值");
                    Verify(Press(Fallback,Key.Up) && !muted && Volume.Value==5,"静音后上键未恢复 5%");
                    Verify(Press(Volume,Key.Down) && Volume.Value==0 && Fallback.IsChecked==fallback,"鼠标操作后误改复选框");
                    Verify(Press(Seek,Key.Down) && Volume.Value==0,"音量下限");
                    Volume.Value=99;
                    Verify(Press(MuteButton,Key.Up) && Volume.Value==100 && !muted,"音量上限");
                    Volume.Value=0;
                    playTone=_=>{};
                    Nav.SelectedIndex=QueueTab;
                    Verify(!Press(Tasks,Key.Space),"队列页误播放");
                    Entry Add(string name) {
                        var item=new Entry(new VideoEngine.Job { Files=[assets[0].Path], Output=Path.Combine(folder,name),
                            Mode=VideoEngine.Mode.Split,Slice=VideoEngine.Slice.HlsTs,Fast=true });
                        queue.Add(item);return item;
                    }
                    var other=Add("other");var one=Add("one");var two=Add("two");
                    RunQueue([JobKey(one.Job),JobKey(two.Job)]);
                    Pause(this,new());
                    await WaitUntil(()=>!running);
                    Verify(paused && one.State=="已完成" && two.State=="等待中","暂停顺序错误");
                    Pause(this,new());
                    await WaitUntil(()=>!running);
                    Verify(two.State=="已完成" && other.State=="等待中","继续队列误启动其他任务");
                    using(var db=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
                        {DataSource=Path.Combine(folder,"state.db")}.ToString()))
                    {
                        db.Open();
                        using var cmd=db.CreateCommand();
                        cmd.CommandText="CREATE TRIGGER failSave BEFORE INSERT ON settings WHEN NEW.k='queue' BEGIN SELECT RAISE(ABORT, 'test write failure'); END";
                        cmd.ExecuteNonQuery();
                        bool notice=false;
                        var dismiss=Dispatcher.InvokeAsync(()=>{
                            var prompt=OwnedWindows.OfType<PromptDialog>().SingleOrDefault();
                            if(prompt!=null){notice=true;prompt.Close();}
                        },System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                        StartQueue(this,new());
                        await dismiss;
                        cmd.CommandText="DROP TRIGGER failSave";
                        cmd.ExecuteNonQuery();
                        Verify(notice && !running && other.State=="等待中" && RunAllButton.IsEnabled,"保存失败残留处理中");
                    }
                    StartQueue(this,new());
                    await WaitUntil(()=>!running);
                    Verify(other.State=="已完成","恢复后无法启动");
                    if(failures.Count>0) throw new Exception(string.Join(" / ",failures));
                    File.WriteAllText(Path.Combine(folder,"result.txt"),"PASS queue and preview");
                    Close();return;
                }
                if(Environment.GetEnvironmentVariable("VTOOL_QUEUE_TIME_TEST")=="1"){
                    await QueueTimeSmoke(folder,Capture);
                    return;
                }
                if(Environment.GetEnvironmentVariable("VTOOL_PALETTE_TEST")=="1"){
                    Manage(new Button{Tag="3"},new());
                    foreach(bool night in new[]{false,true,false}){
                        if(dark!=night) ThemeClick(this,new());
                        await Task.Delay(150);
                        void ColorIs(Brush brush,string hex){
                            if(brush is not SolidColorBrush b || b.Color!=(Color)ColorConverter.ConvertFromString(hex))
                                throw new Exception($"Expected {hex}, got {brush}");
                        }
                        if(!Placeholder.IsVisible || View.IsVisible)throw new Exception("Expected empty player");
                        UpdateLayout();
                        var picker=PickVideo;
                        if(picker.InputHitTest(new Point(picker.ActualWidth/2,picker.ActualHeight/2))==null ||
                            picker.InputHitTest(new Point(picker.ActualWidth-10,9))!=null ||
                            picker.InputHitTest(new Point(9,picker.ActualHeight-9))!=null)
                            throw new Exception("选择视频图标外的空白触发导入");
                        if(Seek.IsEnabled || Seek.Maximum!=0 || Seek.Value!=0)
                            throw new Exception("清空素材后进度条仍可操作");
                        ColorIs(Sidebar.Background,night?"#1B1B1C":"#FAFAFA");
                        if(!ReferenceEquals(PreviewFrame.Background,Sidebar.Background))
                            throw new Exception("空预览与侧栏背景不一致");
                        ColorIs((Brush)FindResource("DropIcon"),night?"#F3F3F3":"#4168CA");
                        Capture(night?"night":"day");
                        ShowIt(View,true);UpdateLayout();
                        ColorIs(PreviewFrame.Background,"#000000");
                        ShowIt(View,false);
                    }
                    File.WriteAllText(Path.Combine(folder,"result.txt"),"PASS palette");
                    Close();return;
                }
                if(Environment.GetEnvironmentVariable("VTOOL_LAYOUT_TEST")=="1"){
                    await LayoutCases(Capture,layoutOnly:true);
                    File.WriteAllText(Path.Combine(folder,"result.txt"),"PASS layout");
                    Close();return;
                }
                if(Environment.GetEnvironmentVariable("VTOOL_CROP_TEST")=="1"){
                    await CropSmoke(folder,Capture);
                    File.WriteAllText(Path.Combine(folder,"result.txt"),"PASS crop");
                    Close();return;
                }
                if(Environment.GetEnvironmentVariable("VTOOL_DECODER_TEST")=="1"){
                    await TestDecoderButton(folder);
                    File.WriteAllText(Path.Combine(folder,"result.txt"),"PASS decoder");
                    Close();return;
                }
                if(Environment.GetEnvironmentVariable("VTOOL_PREVIEW_TEST")=="1"){
                    await PreviewSmoke(folder);
                    Close();return;
                }
                if(Environment.GetEnvironmentVariable("VTOOL_STRESS")=="100")
                {
                    await QueueStress(folder);
                    Close();
                    return;
                }
                if(Environment.GetEnvironmentVariable("VTOOL_HLS_TEST")=="1")
                {
                    // Input fixture: 21 seconds, constant 25 fps and one AAC track.
                    Nav.SelectedIndex=1;
                    void ExpectDirect(bool show)
                    {
                        if(Fast.Visibility!=(show ? Visibility.Visible : Visibility.Collapsed) || Fast.IsEnabled!=show)
                            throw new Exception("直切显示异常 "+CopyStatus.Text);
                    }
                    ExpectDirect(true);
                    Files.UnselectAll();
                    ExpectDirect(false);
                    Files.SelectedIndex=0;
                    Output.Text=folder;
                    External.Text=Path.Combine(folder,"test.srt");
                    File.WriteAllText(External.Text,"1\n00:00:00,000 --> 00:00:01,000\nTest\n");
                    Encrypt.IsChecked=true;
                    ExpectDirect(false);
                    Enqueue(AddQueueButton,new());
                    if(queue.Count!=0 || !Status.Text.Contains("加密")) throw new Exception("加密软字幕未拦截");
                    Encrypt.IsChecked=false;
                    ExpectDirect(true);
                    External.Clear();
                    Fast.IsChecked=true;
                    RefreshOptions();
                    Burn.IsChecked=true;
                    ExpectDirect(false);
                    if(!DisableCopy.IsVisible) throw new Exception("缺少切回转码操作");
                    Enqueue(AddQueueButton,new());
                    if(queue.Count!=0 || Fast.IsChecked!=true) throw new Exception("直切意外入队或转码");
                    Burn.IsChecked=false;
                    ExpectDirect(true);
                    var pcmPath=Path.Combine(folder,"pcm.mkv");
                    using(var make=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ffmpeg")
                    {
                        UseShellExecute=false, CreateNoWindow=true,
                        ArgumentList={"-nostdin","-v","error","-i",assets[0].Path,"-t","1","-c:v","copy","-c:a","pcm_s16le",pcmPath}
                    })!)
                    {
                        await make.WaitForExitAsync();
                        if(make.ExitCode!=0) throw new Exception("生成 PCM 测试片失败");
                    }
                    await Import([pcmPath]);
                    ExpectDirect(true);
                    CheckFiles(assets);
                    ExpectDirect(true);
                    Files.SelectedIndex=1;
                    ExpectDirect(false);
                    if(!CopyStatus.Text.Contains("AAC-LC")) throw new Exception("缺少音轨提示");
                    AudioRule.SelectedIndex=2;
                    ExpectDirect(true);
                    HlsFormat.SelectedIndex=1;
                    AudioRule.SelectedIndex=0;
                    ExpectDirect(false);
                    Files.SelectedIndex=1;
                    ExpectDirect(false);
                    DisableCopyClick(this,new());
                    if(!EncodeBox.IsVisible || Fast.IsChecked==true) throw new Exception("切回转码失败");
                    async Task AwaitCopyCheck()
                    {
                        for(int i=0;i<200 && probingCopy;i++) await Task.Delay(50);
                        if(probingCopy) throw new Exception("等待封装检查超时");
                    }
                    SliceType.SelectedIndex=1;
                    SliceMode.SelectedIndex=(int)VideoEngine.Slice.Times;
                    Parameter.Text="3";
                    CheckFiles(assets);
                    if(ValidateSliceInput()) throw new Exception("短片切点越界未拦截");
                    Files.SelectedIndex=0;
                    CheckFiles([assets[0]]);
                    SliceType.SelectedIndex=1;
                    SliceMode.SelectedIndex=(int)VideoEngine.Slice.Times;
                    Parameter.Text="3";
                    if(!ValidateSliceInput()) throw new Exception("未勾选的短片阻止切片");
                    Files.SelectedIndex=1;
                    SliceMode.SelectedIndex=0;
                    Parameter.Text="6";
                    Format.SelectedIndex=3;
                    await AwaitCopyCheck();
                    ExpectDirect(false);
                    if(!CopyStatus.Text.Contains("PCM")) throw new Exception("TS 未提示不兼容音轨");
                    var tsJob=new VideoEngine.Job{Files=[pcmPath],Output=folder,Format="ts",Fast=true};
                    try { VideoEngine.Processor.CheckContainer(tsJob,assets[1].Source); throw new Exception("TS PCM 通过校验"); }
                    catch(ArgumentException e) when(e.Message.Contains("PCM")) {}
                    async Task CheckTsAudio(VideoEngine.Job job)
                    {
                        var path=(await processor.RunTask(job)).Single();
                        if((await processor.Inspect(path,lifetime.Token)).Audio.Single().Codec!="aac")
                            throw new Exception("TS 音轨丢失");
                    }
                    await CheckTsAudio(tsJob with {Fast=false,Device="cpu"});
                    AudioRule.SelectedIndex=2;
                    await AwaitCopyCheck();
                    ExpectDirect(true);
                    AudioRule.SelectedIndex=0;
                    Files.SelectedIndex=0;
                    await AwaitCopyCheck();
                    ExpectDirect(true);
                    await CheckTsAudio(tsJob with {Files=[assets[0].Path]});
                    Nav.SelectedIndex=2;
                    External.Text=Path.Combine(folder,"test.srt");
                    Start.Text="1";
                    await AwaitCopyCheck();
                    ExpectDirect(false);
                    Start.Text="0";
                    await AwaitCopyCheck();
                    ExpectDirect(true);
                    Nav.SelectedIndex=1;
                    SliceType.SelectedIndex=0;
                    Files.SelectedIndex=0;
                    ExpectDirect(true);
                    ResetPage(this,new());
                    Output.Text=folder;
                    Enqueue(StartButton,new());
                    while(running)await Task.Delay(100);
                    var hls=queue.Single();
                    if(hls.State!="已完成" || hls.Job.Slice!=VideoEngine.Slice.HlsTs || hls.Job.Parameter!="6")
                        throw new Exception("HLS 默认切片失败 "+hls.Info);
                    var master=Path.Combine(hls.Result,"index.m3u8");
                    if(Directory.GetDirectories(hls.Result).Length!=0 || !(await processor.Inspect(master,lifetime.Token)).Audio.Any())
                        throw new Exception("TS 应在根目录且含音轨");
                    var segments=File.ReadLines(master)
                        .Where(line=>line.StartsWith("#EXTINF:"))
                        .Select(line=>double.Parse(line[8..].Split(',')[0],System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                    if(segments.Length!=4 || segments.Where((t,i)=>Math.Abs(t-(i==3?3:6))>.05).Any())
                        throw new Exception("HLS 切点错误 "+string.Join(",",segments));
                    File.WriteAllText(Path.Combine(folder,"result.txt"),"PASS HLS "+master);
                    Close();return;
                }
                await TestStartupUpdate();
                var dialog=new UpdateDialog();
                var logo=dialog.UpdateLogo;
                logo.Margin=new Thickness(0); // Render the mark without the gap before the heading.
                logo.Measure(new Size(24,24));
                logo.Arrange(new Rect(0,0,24,24));
                logo.UpdateLayout();
                if(logo.Template.FindName("BrandMark",logo) is not Border { Child: System.Windows.Shapes.Path })
                    throw new Exception("更新图标未使用矢量路径");
                foreach(int dpi in new[]{96,120,144,192})
                {
                    int pixels=dpi/4;
                    var icon=new RenderTargetBitmap(pixels,pixels,dpi,dpi,PixelFormats.Pbgra32);
                    icon.Render(logo);
                    var bytes=new byte[pixels*pixels*4];
                    icon.CopyPixels(bytes,pixels*4,0);
                    if(bytes[(pixels/2*pixels+pixels-1)*4+3]!=255 || !Enumerable.Range(0,pixels*pixels).Any(i=>BitConverter.ToUInt32(bytes,i*4)==0xffffffff) ||
                       !Enumerable.Range(0,pixels*pixels).Any(i=>BitConverter.ToUInt32(bytes,i*4)==0xff315fdf))
                        throw new Exception($"更新图标颜色异常 {dpi}");
                    var png=new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(icon));
                    using var file=File.Create(Path.Combine(folder,$"logo-{dpi}.png"));
                    png.Save(file);
                }
                dialog.Close();
                Volume.Value=0;
                Seek.Value=1;
                CommitSeek();
                await Task.Delay(1000);
                if(!View.IsVisible || Cover.IsVisible || !IsChild(new System.Windows.Interop.WindowInteropHelper(this).Handle,player.Hwnd)
                    || player.IsPlaying || Math.Abs(player.Time-1000)>250)
                    throw new Exception($"封面定位未进入内嵌暂停预览 {player.State} {player.Time}");
                Play(this,new());await Task.Delay(650);player.Pause();await Task.Delay(250);
                Volume.Value=37;
                await Task.Delay(200);
                if(Math.Abs(player.Volume-37)>1||VolumeLabel.Text!="37%")throw new Exception("预览音量错误 "+player.Volume);
                ToggleMute(this,new());
                await Task.Delay(200);
                if(player.Volume!=0||VolumeLabel.Text!="0%")throw new Exception("预览静音错误 "+player.Volume);
                ToggleMute(this,new());
                await Task.Delay(200);
                if(Math.Abs(player.Volume-37)>1)throw new Exception("解除静音未恢复音量");
                var workArea=SystemParameters.WorkArea;
                if(Math.Abs(ActualWidth-Math.Min(1160,workArea.Width))>1 ||
                   Math.Abs(ActualHeight-Math.Min(780,workArea.Height))>1)
                    throw new Exception("启动尺寸与 ITool 规格不符");
                foreach(var control in new FrameworkElement[]{MaximizeButton, UpdateButton, Imports, ToggleRail})
                {
                    var top=control.TranslatePoint(new Point(),TitleBar).Y;
                    var bottom=TitleBar.ActualHeight-control.ActualHeight-top;
                    if(Math.Min(top,bottom)<7||Math.Abs(top-bottom)>1.5)throw new Exception("标题栏按钮留白异常");
                }
                var initialWidth=Work.ActualWidth;
                ToggleSidebar(this,new());UpdateLayout();
                if(Work.ActualWidth<=initialWidth)throw new Exception("侧栏收起失败");
                ToggleSidebar(this,new());
                ToggleMaximize(this,new());await Task.Delay(350);
                if(WindowState!=WindowState.Maximized)throw new Exception("最大化失败");
                ToggleMaximize(this,new());await Task.Delay(350);
                if(WindowState!=WindowState.Normal)throw new Exception("窗口还原失败");
                ClearCover();ShowIt(View,false);ShowIt(Placeholder,true);
                Capture("light");
                await LayoutCases(Capture);
                Nav.SelectedIndex=0;
                ThemeClick(this,new());Nav.SelectedIndex=1;
                Capture("dark");
                Width=MinWidth;Height=MinHeight;await Task.Delay(300);
                Nav.SelectedIndex=0;
                Capture("compact");
                if(TitleBar.ActualWidth<650||Work.ActualWidth<310)throw new Exception("最小窗口布局异常");
                Width=Math.Min(1160,workArea.Width);Height=Math.Min(780,workArea.Height);
                ShowIt(View,true);ShowIt(Placeholder,false);
                Nav.SelectedIndex=3;LayoutMode.SelectedIndex=3;
                Nav.SelectedIndex=2;Start.Text="0.4";End.Text="2.4";Output.Text=folder;
                Device.SelectedIndex=Array.IndexOf(available,"qsv")>=0?Array.IndexOf(available,"qsv"):1;
                Enqueue(StartButton,new());
                while(running)await Task.Delay(200);
                Capture("queue");
                var entry=queue.Last();
                if(entry.State!="已完成")throw new Exception(entry.Info);
                if(!entry.Info.Contains("解码 →") || !entry.Info.Contains(entry.Result))
                    throw new Exception("队列缺少处理路径或输出位置 " + entry.Info);
                var src=await processor.Inspect(entry.Result);
                if(Math.Abs(src.Duration-2)>.15)throw new Exception("时间裁剪失败");
                await InteractionSmoke(folder);
                await Task.Run(()=>TestShortcut(folder));
                File.WriteAllText(Path.Combine(folder,"result.txt"),$"PASS {entry.Job.Device} {src.Duration} preview={player.State} audio={src.Audio.Count()}");
            }catch(Exception ex){File.WriteAllText(Path.Combine(folder,"result.txt"),ex.ToString());}
            Close();
        };
    }
}
