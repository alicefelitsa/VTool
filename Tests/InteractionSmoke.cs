using System.IO;
using System.Windows;
using System.Windows.Controls;
using VideoEngine;

namespace Studio;
public partial class MainWindow
{
    async Task InteractionSmoke(string folder)
    {
        void Check(bool ok,string message)
        {
            if(!ok)throw new Exception(message);
            File.AppendAllText(Path.Combine(folder,"interaction.txt"),"PASS "+message+"\n");
        }
        async Task WaitForQueue()
        {
            while(running)await Task.Delay(100);
        }
        var sounds=new List<string>();
        playTone=sounds.Add;
        Check(ToneIds.SequenceEqual(LocalTones.ContainsKey("Codex")
            ? new[]{"bubble","Codex","off"} : new[]{"bubble","off"}) && Tone.Items.Count==ToneIds.Length,
            "only bubble, optional Codex and mute");
        foreach(var id in ToneIds.Where(x=>x!="off").Append("warning"))
        {
            using var stream=ToneStream(id);
            using var header=new BinaryReader(stream,System.Text.Encoding.ASCII,true);
            stream.Position=28;
            int bytesPerSecond=header.ReadInt32();
            Check(bytesPerSecond>0 && (stream.Length-44)*5==6L*bytesPerSecond,"duration "+id);
            if(id=="Codex")
            {
                stream.Position=44+bytesPerSecond*9/10;
                Check(bytesPerSecond==192000 && Enumerable.Range(0,bytesPerSecond*3/20).Any(_=>Math.Abs((int)header.ReadInt16())>256),"extended Codex tail");
            }
            stream.Position=0;
            using var sound=new System.Media.SoundPlayer(stream);
            sound.Load();
            Check(sound.IsLoadCompleted,"tone "+id);
        }
        Tone.SelectedIndex=ToneIds.Length-1;
        NotifyBatch();
        Check(!Audition.IsEnabled&&sounds.Count==0,"disable notifications");
        Tone.SelectedIndex=0;PreviewTone(this,new());
        Check(sounds.SequenceEqual(new[]{"bubble"})&&store.Load<string>("completionTone")=="bubble","audition and persist");
        sounds.Clear();
        var first=assets.First();
        var copy=Path.Combine(folder,"second video"+Path.GetExtension(first.Path));
        if(new FileInfo(first.Path).Length>2000000)return;
        ClearDone(this,new());
        Check(queue.Count==0,"clear completed");
        Nav.SelectedIndex=0;
        File.Copy(first.Path,copy);
        var bad=Path.Combine(folder,"bad.mkv");File.WriteAllText(bad,"not video");
        var data=new DataObject(DataFormats.FileDrop,new[]{copy,bad});
        await Import((string[])data.GetData(DataFormats.FileDrop)!);
        Check(assets.Count==2&&Status.Text.Contains("1 项无法识别"),"mixed import");
        Files.SelectedIndex=1;
        Manage(new Button{Tag="0"},new());
        Check(assets[0].Path==copy,"move up");
        Files.SelectedIndex=0;
        Manage(new Button{Tag="1"},new());
        Check(assets[0].Path==first.Path,"move down");
        Files.SelectedIndex=1;
        Manage(new Button{Tag="2"},new());
        Check(assets.Count==1&&Files.SelectedIndex==0,"remove and select");
        await Import([first.Path.ToUpperInvariant(),Path.Combine(Path.GetDirectoryName(first.Path)!,".",first.Name)]);
        Check(assets.Count==1 && Status.Text.Contains("跳过 2 项重复素材"),"duplicate import normalized");
        Nav.SelectedIndex=3;LayoutMode.SelectedIndex=0;
        await Import([first.Path]);
        Check(assets.Count==2,"allow repeated composition source");
        Enqueue(AddQueueButton,new());Enqueue(AddQueueButton,new());
        Check(queue.Single().Job.Files.Length==2,"deduplicate composition as a whole");
        Nav.SelectedIndex=0;Enqueue(AddQueueButton,new());
        Check(queue.Count==2 && Status.Text.Contains("跳过 1 项重复任务"),"same batch duplicates");
        ClearQueueIfConfirmed(_=>true);
        // Exercise the same estimates, queue snapshots and FFmpeg outputs as the desktop.
        Nav.SelectedIndex=3;
        ResetOptions(this,new());
        SizeTarget.SelectedIndex=2;
        Check(TargetBox.IsVisible && !Bitrate.IsEnabled && !Quality.IsEnabled,"size in compose");
        int expected=(int)(first.Bytes*8d/1000/first.Source.Duration*.70*.97-Processor.AudioKbps);
        async Task<string> ExportBudget(double seconds,double bytes,string label)
        {
            Enqueue(AddQueueButton,new());
            var item=queue.Single().Job;
            Check(item.Mode==mode && item.Bitrate>0 && RateHint.Text.Contains($"{item.Bitrate} kbps"),label+" consistent rate");
            var outputs=await processor.RunTask(item with {Device="cpu",Output=folder});
            string file=outputs.Single();
            Check(Path.GetDirectoryName(file)==folder,label+" direct output");
            var source=await processor.Inspect(file);
            Check(source.Video.Width<=first.Source.Video.Width && source.Video.Height<=first.Source.Video.Height,label+" output dimensions");
            double ratio=new FileInfo(file).Length/(bytes*.70);
            Check(Math.Abs(source.Duration-seconds)<.2 && ratio is >.65 and <1.35,
                $"{label} duration={source.Duration:F2} actual/target={ratio:P1}");
            ClearQueueIfConfirmed(_=>true);
            return file;
        }
        await ExportBudget(first.Source.Duration*2,first.Bytes*2,"join");
        LayoutMode.SelectedIndex=(int)Layout.Horizontal;
        Check(Estimate(first,"first").Seconds==first.Source.Duration,"mix shortest duration");
        await ExportBudget(first.Source.Duration,first.Bytes,"side by side");
        Files.SelectedIndex=1;Manage(RemoveAssets,new());
        LayoutMode.SelectedIndex=(int)Layout.Intro;
        Extra.Text=bad;
        Extra.Text=copy;
        EndClip.Text=first.Path;
        for(int i=0;i<100 && clips==null;i++) await Task.Delay(50);
        Check(clips?.Length==2,"probe head and tail");
        await ExportBudget(first.Source.Duration*3,first.Bytes*3,"intro and outro");
        LayoutMode.SelectedIndex=(int)Layout.Audio;
        Check(Estimate(first,"").Tracks==1,"replacement reserves one track");
        Nav.SelectedIndex=2;
        SizeTarget.SelectedIndex=2;
        Start.Text="1"; End.Text="3";
        Check(TargetBox.IsVisible && RateHint.Text.Contains("预计 2 秒") && Estimate(first,"first").Rate(70,"mp4")==expected,"trim duration and rate");
        var shorter=await ExportBudget(2,first.Bytes*2/first.Source.Duration,"trim");
        End.Clear();
        Check(Math.Abs(Estimate(first,"first").Seconds-first.Source.Duration+1)<.001,"trim to end");
        End.Text=".5";
        Enqueue(AddQueueButton,new());
        Check(queue.Count==0 && RateHint.Text.Contains("起止"),"invalid trim rejected");
        Start.Text="0";End.Clear();
        await Import([shorter]);
        End.Text="3";
        Enqueue(AddQueueButton,new());
        Check(queue.Count==0,"reject whole invalid batch");
        End.Text="1.5";
        Enqueue(AddQueueButton,new());
        Check(queue.Count==2 && queue[0].Job.Bitrate==expected &&
            queue[1].Job.Bitrate==Estimate(assets[1],"first").Rate(70,"mp4"),"per-file trim rates");
        ClearQueueIfConfirmed(_=>true);
        Nav.SelectedIndex=3;LayoutMode.SelectedIndex=(int)Layout.Vertical;
        Check(Math.Abs(Estimate(first,"first").Seconds-2)<.2,"unequal duration mix");
        double mixLength=assets[1].Source.Duration;
        double mixBytes=first.Bytes*mixLength/first.Source.Duration;
        await ExportBudget(mixLength,mixBytes,"vertical");
        await Import([first.Path,shorter]);
        LayoutMode.SelectedIndex=(int)Layout.Grid;
        Check(assets.Count==4 && Math.Abs(Estimate(first,"first").Seconds-2)<.2,"four-way shortest duration");
        await ExportBudget(mixLength,mixBytes,"grid");
        while(assets.Count>1)assets.RemoveAt(assets.Count-1);
        Files.SelectedIndex=0;
        foreach(var overlay in new[]{Layout.Pip,Layout.Watermark,Layout.Text,Layout.Audio})
        {
            LayoutMode.SelectedIndex=(int)overlay;
            Extra.Text=overlay switch
            {
                Layout.Text=>"视频样例",
                Layout.Watermark=>Path.Combine(folder,"compact.png"),
                _=>copy
            };
            Check(Estimate(first,"first").Bytes==first.Bytes && Estimate(first,"first").Rate(70,"mp4")==expected,
                "main video budget "+overlay);
            await ExportBudget(first.Source.Duration,first.Bytes,overlay.ToString());
        }
        Nav.SelectedIndex=2;
        Fast.IsChecked=true;RefreshOptions();
        Check(TargetPercent==0 && !EncodeBox.IsVisible,"trim copy ignores target");
        Fast.IsChecked=false;RefreshOptions();
        foreach(var index in new[]{1,2,3,4})
        {
            SizeTarget.SelectedIndex=index;
            Check(Estimate(first,"first").Rate(targets[index],"mp4")==
                (int)(first.Bytes*8d/1000/first.Source.Duration*targets[index]/100*.97-Processor.AudioKbps),
                "trim percent "+targets[index]);
        }
        Nav.SelectedIndex=1;
        Check(TargetBox.IsVisible && TargetPercent==0 && Bitrate.IsEnabled && Quality.IsEnabled,"split quality");
        QualityId=1;
        foreach (int type in new[]{0,1})
        {
            SliceType.SelectedIndex=type;
            var initial=RateHint.Text;
            var example=BitrateExample.Text;
            Check(BitrateExample.IsVisible && example.StartsWith("例如 ") && initial.Contains(example[3..]+" kbps") && Bitrate.Text=="","rate example "+type);
            QualityId=0;
            Check(BitrateExample.Text!=example && RateHint.Text.Contains(BitrateExample.Text[3..]+" kbps"),"quality example "+type);
            Check(initial!=RateHint.Text && RateHint.Text.Contains("预计输出大小"),"preset estimate "+type);
            Enqueue(AddQueueButton,new());
            QualityId=1;
            Enqueue(AddQueueButton,new());
            Check(queue.Count==2 && queue[0].Job.Quality==18 && queue[1].Job.Quality==22,"distinct presets "+type);
            Bitrate.Text="2100";
            Check(!BitrateExample.IsVisible,"hide example on input "+type);
            Check(!Quality.IsEnabled && RateHint.Text.Contains("2100 kbps"),"manual split "+type);
            SizeTarget.SelectedIndex=2;
            Check(!Bitrate.IsEnabled && !Quality.IsEnabled && RateHint.Text.Contains("合计约"),"split budget "+type);
            Enqueue(AddQueueButton,new());
            Check(queue.Count==3 && queue.Last().Job.SplitSizePercent==70 && queue.Last().Job.Bitrate==0,"split snapshot "+type);
            var extra=Resolutions.Single(b=>(int)b.Tag==480);
            extra.IsChecked=true;
            if(first.Source.Video.Height<=480)
                Check(!extra.IsVisible && SelectedHeight==0,"no upscale "+type);
            else
            {
                Check(SelectedHeight==480 && RateHint.Text.Contains("480p") && RateHint.Text.Contains("共用音轨")==(type==0),"split height "+type);
                Enqueue(AddQueueButton,new());
                Check(queue.Count==4 && queue.Last().Job.Heights.SequenceEqual([480]),"single split snapshot "+type);
                queue.RemoveAt(3);
            }
            Resolutions.First().IsChecked=true;
            Fast.IsChecked=true;RefreshOptions();
            for(int wait=0;wait<200 && probingCopy;wait++) await Task.Delay(50);
            Check(TargetPercent==0 && !EncodeBox.IsVisible && RateHint.IsVisible && RateHint.Text.Contains("合计约"),"direct size "+type);
            Enqueue(AddQueueButton,new());
            Check(queue.Count==4 && queue.Last().Job.Fast && queue.Last().Job.Bitrate==0,"direct snapshot "+type);
            if(type==0)
            {
                Burn.IsChecked=true;
                Check(!Fast.IsEnabled && DisableCopy.IsVisible && CopyStatus.Text.Contains("烧录"),"copy disabled for burn");
                Enqueue(AddQueueButton,new());
                Check(queue.Count==4 && RateHint.Text.Contains("直切无法烧录"),"reject burn in copy mode");
                Burn.IsChecked=false;
                Check(Fast.IsEnabled && Fast.IsChecked==true,"copy restored after burn");
            }
            Fast.IsChecked=false;RefreshOptions();
            Bitrate.Clear();SizeTarget.SelectedIndex=0;
            Check(BitrateExample.IsVisible && BitrateExample.Text==example,"restore example "+type);
            ClearQueueIfConfirmed(_=>true);
        }
        SliceType.SelectedIndex=0;
        SizeTarget.SelectedIndex=0;
        Nav.SelectedIndex=0;ResetOptions(this,new());
        await Task.Delay(500);
        Nav.SelectedIndex=2;
        Seek.Value=.75;Mark(MarkStart,new());
        Seek.Value=2.5;Mark(MarkEnd,new());
        Check(double.Parse(Start.Text)==.75&&double.Parse(End.Text)==2.5,"mark range");
        Nav.SelectedIndex=1;
        Check(SliceType.Items.Count==2 && HlsFormat.Items.Count==2 && SliceMode.Items.Count==5,"two-level slice options");
        void CheckNumericInput(TextBox field)
        {
            Check(!System.Windows.Input.InputMethod.GetIsInputMethodEnabled(field),"disable IME "+field.Name);
            field.Text="6";
            field.CaretIndex=1;
            field.SelectedText="我";
            Check(field.Text=="6","reject committed 6我 "+field.Name);
            field.Text="6我";
            Check(field.Text=="6","reject direct 6我 "+field.Name);
            field.SelectAll();
            field.SelectedText="2.5";
            Check(field.Text=="2.5","replace decimal "+field.Name);
        }
        CheckNumericInput(HlsSeconds);
        HlsSeconds.Text="0";
        Enqueue(StartButton,new());
        Check(SliceError.IsVisible && queue.Count==0 && !running,"block zero HLS duration");
        Encrypt.IsChecked=true;
        HlsSeconds.Text="4";
        foreach(var format in new[]{Slice.HlsTs,Slice.HlsMp4}){
            HlsFormat.SelectedIndex=format==Slice.HlsTs?0:1;
            Check(HlsOptions.IsVisible && !SliceMode.IsVisible && Encrypt.IsVisible==(format==Slice.HlsTs) &&
                !FormatRow.IsVisible && Quality.IsEnabled && Fast.IsVisible,"stream options "+format);
            Enqueue(AddQueueButton,new());
            var job=queue.Last().Job;
            Check(job.Slice==format && job.Parameter=="4" && job.Encrypt==(format==Slice.HlsTs),"stream snapshot "+format);
        }
        SliceType.SelectedIndex=1;
        CheckNumericInput(Parameter);
        Parameter.Text="6";
        Parameter.CaretIndex=1;
        var keyboard=System.Windows.Input.InputManager.Current.PrimaryKeyboardDevice;
        var composition=new System.Windows.Input.TextComposition(System.Windows.Input.InputManager.Current,Parameter,"w");
        var typed=new System.Windows.Input.TextCompositionEventArgs(keyboard,composition)
            {RoutedEvent=System.Windows.Input.TextCompositionManager.PreviewTextInputEvent};
        Parameter.RaiseEvent(typed);
        Check(typed.Handled && Parameter.Text=="6","reject typed 6w");
        Parameter.SelectAll();
        var paste=new DataObjectPastingEventArgs(new DataObject(DataFormats.UnicodeText,"6w"),false,DataFormats.UnicodeText);
        Parameter.RaiseEvent(paste);
        Check(paste.CommandCancelled,"reject pasted 6w");
        Parameter.Text="6w";
        Check(Parameter.Text=="6","reject direct 6w");
        Parameter.Text=".";
        Enqueue(AddQueueButton,new());
        Check(queue.Count==2 && SliceError.IsVisible,"block invalid duration before enqueue");
        Parameter.Text="2.5";
        Check(ValidateSliceInput(),"decimal duration");
        SliceMode.SelectedIndex=(int)Slice.Count;
        Check(!ValidateSliceInput(),"integer count only");
        SliceMode.SelectedIndex=(int)Slice.Times;
        Parameter.Text="1，2.5, 3";
        Check(ValidateSliceInput(),"multiple cut points");
        Parameter.Text="3,1";
        Check(!ValidateSliceInput(),"reject unordered cut points");
        Parameter.Text="2";
        for(int i=0;i<5;i++){
            SliceMode.SelectedIndex=i;
            Check(SliceMode.IsVisible && !HlsOptions.IsVisible && Parameter.IsVisible==(i!=4) &&
                !Encrypt.IsVisible && FormatRow.IsVisible && Fast.IsVisible,"slice options "+i);
            Enqueue(AddQueueButton,new());
            var job=queue.Last().Job;
            Check(job.Slice==(Slice)i && job.Parameter=="2" && !job.Encrypt,"file snapshot "+i);
        }
        SliceType.SelectedIndex=0;
        Check(queue.Count==7 && HlsSeconds.Text=="4" && SelectedSlice==Slice.HlsMp4,"separate slice parameters");
        ClearQueueIfConfirmed(_=>true);
        Nav.SelectedIndex=3;
        for(int i=0;i<9;i++){
            LayoutMode.SelectedIndex=i;
            Check((PlaceBox.Visibility==Visibility.Visible)==(i is 2 or 3 or 8)&&
                (TailBox.Visibility==Visibility.Visible)==(i==1)&&
                (ExtraBox.Visibility==Visibility.Visible)==(i is 1 or 2 or 3 or 7 or 8),"compose options "+i);
        }
        Position.SelectedIndex=1;
        Nav.SelectedIndex=0;AudioRule.SelectedIndex=SubRule.SelectedIndex=5;
        ((CheckBox)AudioTracks.Children[1]).IsChecked=true;
        ((CheckBox)SubTracks.Children[0]).IsChecked=true;
        Check(Rule(true)=="2"&&Rule(false)=="3","explicit audio and sub selection");
        ResetOptions(this,new());
        Check(SelectedSlice==Slice.HlsMp4 && HlsSeconds.Text=="4" && Position.SelectedIndex==1 &&
            Start.Text!="" && SelectedHeight==0,"encode reset preserves other pages");
        QualityId=0;
        Check(RateHint.Text.Contains("高画质") && RateHint.Text.Contains("预览为原片"),"quality guidance");
        Bitrate.Text="2300";
        Check(!Quality.IsEnabled&&RateHint.Text.Contains("指定码率"),"manual overrides quality");
        SizeTarget.SelectedIndex=2;
        int budget=Estimate(first,"first").Rate(70,"mp4");
        Check(!Bitrate.IsEnabled&&!Quality.IsEnabled&&RateHint.Text.Contains($"{budget} kbps"),"target rate");
        Check(Estimate(first,"all").Rate(70,"mp4")==budget-Processor.AudioKbps,"multi audio budget");
        Enqueue(AddQueueButton,new());
        Check(queue.Count==1&&queue[0].Job.Bitrate==budget&&queue[0].Settings.Contains($"{budget} kbps"),"rate snapshot");
        Check(QueueBadge.IsVisible&&QueueCount.Text=="1"&&AddQueueButton.Content.ToString()=="已加入 1 项","queue feedback");
        Check(Equals(AddQueueButton.Background,FindResource("AddedSoft")) &&
            Equals(AddQueueButton.Foreground,FindResource("AddedInk")),"indigo confirmation");
        var original=queue.Single().Job;
        Enqueue(AddQueueButton,new());
        Check(queue.Count==1 && Equals(AddQueueButton.Content,"已在队列中") && Status.Text.Contains("无需重复"),"duplicate waiting");
        queue[0].State="处理中";Enqueue(AddQueueButton,new());
        Check(queue.Count==1,"duplicate running");
        queue[0].State="等待中";
        Check(JobKey(original)==JobKey(original with{Output=original.Output.ToUpperInvariant()+"\\",Crop="unused",Quality=32}),
            "ignore inactive parameters");
        foreach(var variant in new[]{original with{Heights=[720]},original with{Bitrate=budget+1},
            original with{Codec="hevc"},original with{Output=Path.Combine(folder,"other")},
            original with{Mode=Mode.Split},original with{Audio="all"},original with{Subs="all"}})
            Check(JobKey(original)!=JobKey(variant),"distinct job settings");
        var trim=original with{Mode=Mode.Trim};
        Check(JobKey(trim)!=JobKey(trim with{Start=1}),"distinct trim ranges");
        var hls=original with{Mode=Mode.Split,Slice=Slice.HlsTs};
        Check(JobKey(hls)==JobKey(hls with{Format="mkv"}) &&
            JobKey(hls)!=JobKey(hls with{Slice=Slice.HlsMp4}),"HLS uses slice format only");
        var join=original with{Mode=Mode.Compose,Layout=Layout.Join,Files=[first.Path,copy]};
        Check(JobKey(join)!=JobKey(join with{Files=[copy,first.Path]}),"composition order matters");
        var sameName=Path.Combine(Directory.CreateDirectory(Path.Combine(folder,"another")).FullName,first.Name);
        File.Copy(first.Path,sameName);
        await Import([sameName,sameName]);
        Enqueue(AddQueueButton,new());
        Check(queue.Count==2 && assets.Count==2 && Status.Text.Contains("已加入 1 项，已跳过 1 项"),"partial duplicate batch");
        Files.SelectedIndex=1;Manage(RemoveAssets,new());
        queue.RemoveAt(1);SaveQueue();
        foreach(string state in new[]{"已完成","失败","已取消"})
        {
            queue[0].State=state;Enqueue(AddQueueButton,new());
            Check(queue.Count==2 && queue[1].State=="等待中","allow re-add "+state);
            queue.RemoveAt(1);
        }
        queue[0].State="等待中";SaveQueue();
        var duplicateRetry=new Entry(original){State="失败"};
        queue.Add(duplicateRetry);
        Tasks.SelectedItem=duplicateRetry;
        Retry(this,new());
        Check(!running && duplicateRetry.State=="失败" && QueueNotice.Text.Contains("跳过 1 项"),
            "retry cannot duplicate pending job");
        queue.Remove(duplicateRetry);
        foreach(var count in new[]{"1","10","99","99+"})
        {
            QueueCount.Text=count;
            UpdateLayout();
            var bounds=QueueCount.TransformToAncestor(QueueBadge).TransformBounds(new Rect(QueueCount.RenderSize));
            Check(QueueBadge.ActualWidth==QueueBadge.ActualHeight && QueueBadge.ActualHeight>0 &&
                bounds.Left>=0 && bounds.Right<=QueueBadge.ActualWidth &&
                Math.Abs(bounds.Left+bounds.Right-QueueBadge.ActualWidth)<=1 &&
                Math.Abs(bounds.Top+bounds.Bottom-QueueBadge.ActualHeight)<=1, "round badge "+count);
        }
        RefreshQueueBadge();
        Nav.SelectedIndex=QueueTab;Tasks.SelectedIndex=0;
        Check(RunAllButton.IsEnabled&&!RetryButton.IsEnabled&&RemoveButton.IsEnabled&&!EmptyQueue.IsVisible,"waiting actions");
        RemoveTask(this,new());
        Check(!QueueBadge.IsVisible&&!RemoveButton.IsEnabled&&!OpenButton.IsEnabled&&QueueHint.Text=="队列为空","remove feedback");
        Nav.SelectedIndex=0;ResetOptions(this,new());
        Check(TargetPercent==0&&Bitrate.IsEnabled&&Quality.IsEnabled,"reset target");
        Fast.IsChecked=true;RefreshOptions();
        for(int wait=0;wait<200 && probingCopy;wait++) await Task.Delay(50);
        Check(!EncodeBox.IsVisible&&CopyBox.IsVisible,"stream copy options");
        Enqueue(new Button(),new());
        Check(queue.Single().Job.Fast,"enqueue snapshot");
        var existing=queue.Single();
        Enqueue(StartButton,new());
        Check(queue.Count==1 && ReferenceEquals(existing,queue.Single()) && running && QueueNotice.IsVisible,
            "start reuses waiting job");
        Cancel(this,new());await WaitForQueue();
        Fast.IsChecked=false;RefreshOptions();
        Nav.SelectedIndex=QueueTab;
        Check(queue[0].State=="已取消"&&sounds.Count==0,"cancel job silently");
        Tasks.SelectedIndex=0;Retry(this,new());await WaitForQueue();
        Check(queue[0].State=="已完成"&&File.Exists(queue[0].Result),"retry job");
        Check(sounds.SequenceEqual(new[]{"bubble"}),"single success tone");
        var exported=queue[0].Result;
        queue.Add(new Entry(queue[0].Job with{Output=Path.Combine(folder,"retry")}){ State="失败" });
        Tasks.SelectAll();
        Check(Tasks.SelectionMode==SelectionMode.Extended && Tasks.SelectedItems.Count==2 &&
            RetryButton.IsEnabled && !OpenButton.IsEnabled && SelectionHint.IsVisible,"multiple selection");
        Retry(this,new());await WaitForQueue();
        Check(queue.All(x=>x.State=="已完成") && Tasks.SelectedItems.Count==2 && sounds.Count==2,"retry selected batch");
        queue.Add(new Entry(queue[0].Job){ State="处理中" });
        queue.Add(new Entry(queue[0].Job){ State="已取消" });
        Tasks.UnselectAll();
        Tasks.SelectedItems.Add(queue[1]);Tasks.SelectedItems.Add(queue[2]);Tasks.SelectedItems.Add(queue[3]);
        RemoveTask(this,new());
        Check(queue.Count==2 && queue[1].State=="处理中" && !RemoveButton.IsEnabled &&
            store.Load<Entry[]>("queue")!.Length==2,"remove selected protects active");
        queue[1].State="已取消";
        RemoveTask(this,new());
        for(int i=0;i<11;i++)queue.Add(new Entry(queue[0].Job));
        SaveQueue();
        Check(ClearQueueButton.IsEnabled && QueueCount.Text=="11","clear all enabled");
        foreach(bool accept in new[]{false,true})
        {
            ThemeClick(this,new());
            var dialog=PromptDialog.ClearTasks(queue.Count);
            dialog.Owner=this;
            bool ready=false;
            dialog.ContentRendered+=(_,_)=>{
                ready=dialog.CancelButton.IsKeyboardFocused && dialog.Heading.Text.Contains("12")
                    && dialog.ConfirmButton.IsVisible && dialog.WindowStyle==WindowStyle.None;
                var button=accept?dialog.ConfirmButton:dialog.CancelButton;
                var peer=new System.Windows.Automation.Peers.ButtonAutomationPeer(button);
                ((System.Windows.Automation.Provider.IInvokeProvider)peer).Invoke();
            };
            var confirmed=dialog.ShowDialog()==true;
            Check(ready && confirmed==accept,"themed clear dialog "+dark+" confirm="+accept);
            var notice=new PromptDialog("操作提示","请先添加视频。"){Owner=this};
            notice.ContentRendered+=(_,_)=>{
                ready=notice.WindowStyle==WindowStyle.None && notice.ConfirmButton.IsKeyboardFocused &&
                    !notice.CancelButton.IsVisible && notice.Details.Text=="请先添加视频。" &&
                    notice.ConfirmButton.Background==FindResource("Brand");
                notice.Close();
            };
            ready=false;
            notice.ShowDialog();
            Check(ready,"themed notice "+dark);
        }
        ClearQueueIfConfirmed(count=>false);
        Check(queue.Count==12 && store.Load<Entry[]>("queue")!.Length==12,"decline clear all");
        queue[1].State="处理中";RefreshQueueBadge();
        ClearQueueIfConfirmed(_=>throw new Exception("活动队列不能清空"));
        Check(!ClearQueueButton.IsEnabled && queue.Count==12,"protect active queue");
        Nav.SelectedIndex=0;
        var third=Path.Combine(folder,"third.mkv");
        var fourth=Path.Combine(folder,"fourth.mkv");
        File.Copy(first.Path,third);File.Copy(first.Path,fourth);
        await Import([copy,third,fourth]);
        Files.SelectedIndex=0;
        Seek.Value=1;
        Files.SelectedItems.Add(assets[2]);
        Check(Files.SelectionMode==SelectionMode.Extended && Seek.Value==1 && !AssetUp.IsEnabled &&
            !AssetDown.IsEnabled && RemoveAssets.Content.ToString()!.Contains("2"),"asset multi selection keeps preview");
        Manage(RemoveAssets,new());
        Check(assets.Select(a=>a.Path).SequenceEqual(new[]{copy,fourth}) && Files.SelectedIndex==0 &&
            previewAsset?.Path==copy && AssetDown.IsEnabled,"remove disjoint assets in order");
        Files.SelectAll();
        Manage(RemoveAssets,new());
        Check(assets.Count==0 && Placeholder.IsVisible && !RemoveAssets.IsEnabled && queue.Count==12 &&
            queue[0].Job.Files.Contains(first.Path) && new[]{first.Path,copy,third,fourth}.All(File.Exists),"remove all keeps files and queue");
        await Import([first.Path]);
        Nav.SelectedIndex=QueueTab;
        queue[1].State="失败";queue[2].State="已取消";paused=true;RefreshQueueBadge();
        ClearQueueIfConfirmed(count=>count==12);
        Check(queue.Count==0 && !paused && !QueueBadge.IsVisible && !ClearQueueButton.IsEnabled &&
            store.Load<Entry[]>("queue")!.Length==0 && File.Exists(exported) && File.Exists(first.Path),"clear all preserves files");
        Nav.SelectedIndex=0;
        Manage(new Button{Tag="3"},new());
        Check(assets.Count==0&&Placeholder.IsVisible,"clear assets");
        Nav.SelectedIndex=1;
        ResetPage(this,new());
        Check(Fast.Visibility==Visibility.Collapsed && !Fast.IsEnabled && CopyStatus.Text.Contains("添加视频"),"copy needs input");
        var pcm=Path.Combine(folder,"pcm.mkv");
        var mpeg=Path.Combine(folder,"mpeg.mkv");
        using(var proc=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ffmpeg")
        {
            UseShellExecute=false, CreateNoWindow=true,
            ArgumentList={"-nostdin","-v","error","-i",first.Path,"-map","0:v:0","-map","0:a:0","-t","1","-c:v","copy","-c:a","pcm_s16le",pcm,
                "-map","0:v:0","-t","1","-c:v","mpeg4",mpeg}
        })!)
        {
            await proc.WaitForExitAsync();
            Check(proc.ExitCode==0,"generate incompatible samples");
        }
        await Import([first.Path,copy]);
        Check(SliceCount.IsVisible && SliceCount.Text=="已选 1 / 2 项","first import selection");
        Files.SelectAll();
        Check(Fast.IsVisible && Fast.IsEnabled && CopyStatus.Text.Contains("2 个支持") && Fast.IsChecked==false,"compatible batch");
        Fast.IsChecked=true;RefreshOptions();
        await Import([pcm,mpeg]);
        Check(Fast.IsEnabled && SliceCount.Text=="已选 2 / 4 项","unselected import does not block");
        Files.SelectAll();
        Check(Fast.Visibility==Visibility.Collapsed && !Fast.IsEnabled && CopyStatus.Text.Contains("共 4 个视频，2 个支持") && CopyStatus.Text.Contains("AAC-LC"),"mixed batch");
        Files.SelectedIndex=3;
        Check(CopyStatus.Text.Contains("MPEG4") && DisableCopy.IsVisible,"selected video reason");
        Enqueue(AddQueueButton,new());
        Check(queue.Count==0 && Fast.IsChecked==true,"no silent fallback");
        DisableCopyClick(this,new());
        Check(!Fast.IsEnabled && Fast.IsChecked==false && EncodeBox.IsVisible,"explicit encode");
        Check(SliceCount.Text=="已选 1 / 4 项","single selection scope");
        Check(Fast.Visibility==Visibility.Collapsed && !Fast.IsEnabled && CopyStatus.Text.Contains("MPEG4"),"incompatible selected");
        Enqueue(AddQueueButton,new());
        Check(queue.Single().Job.Files.Single()==mpeg,"queue selected encode");
        Files.UnselectAll();
        Check(!Fast.IsEnabled && !StartButton.IsEnabled && !AddQueueButton.IsEnabled,"empty scope");
        Enqueue(AddQueueButton,new());
        Check(queue.Count==1,"never enqueue all on empty selection");
        Files.SelectedIndex=1;
        Check(Fast.IsEnabled && SliceCount.Text=="已选 1 / 4 项","compatible selected");
        Fast.IsChecked=true;RefreshOptions();
        Files.SelectedItems.Add(assets[2]);
        Check(Fast.Visibility==Visibility.Collapsed && !Fast.IsEnabled && CopyStatus.Text.Contains("AAC-LC"),"multi change same preview");
        Files.SelectedItems.Remove(assets[2]);
        Files.SelectedItems.Add(assets[0]);
        Check(Fast.IsEnabled && SliceCount.Text=="已选 2 / 4 项","multi compatible");
        Enqueue(AddQueueButton,new());
        Check(queue.Skip(1).Select(x=>x.Job.Files.Single()).SequenceEqual(new[]{first.Path,copy}) &&
            queue.Skip(1).All(x=>x.Job.Fast),"queue selected in list order");
        Files.UnselectAll();Files.SelectedIndex=1;
        Enqueue(StartButton,new());
        await WaitForQueue();
        Check(queue.Count==3 && queue[2].State=="已完成" && File.Exists(Path.Combine(queue[2].Result,"index.m3u8"))
            && queue.Take(2).All(x=>x.State=="等待中"),"start selected only");
        ClearQueueIfConfirmed(_=>true);
        Nav.SelectedIndex=1;
        SliceType.SelectedIndex=1;
        if(probingCopy && Fast.IsChecked==true && !Fast.IsEnabled)
            Check(!StartButton.IsEnabled && !AddQueueButton.IsEnabled,"pending copy check blocks actions");
        for(int i=0;i<260 && probingCopy;i++) await Task.Delay(50);
        Check(!probingCopy && Fast.IsEnabled && AddQueueButton.IsEnabled,"ordinary copy ready");
        Enqueue(AddQueueButton,new());
        Check(queue.Single().Job.Files.Single()==copy,"ordinary selected only");
        ClearQueueIfConfirmed(_=>true);
        ResetPage(this,new());
        Check(Fast.IsEnabled && ReferenceEquals(Files.SelectedItem,assets[1]) && Files.SelectedItems.Count==1,"reset preserves selection");
        Files.SelectedIndex=3;
        Manage(RemoveAssets,new());
        Files.SelectAll();
        AudioRule.SelectedIndex=2;
        HlsFormat.SelectedIndex=1;
        Check(Fast.IsVisible && Fast.IsEnabled && CopyStatus.Text.Contains("3 个支持"),"fmp4 omit incompatible audio");
        AudioRule.SelectedIndex=0;
        Check(Fast.Visibility==Visibility.Collapsed && !Fast.IsEnabled && CopyStatus.Text.Contains("pcm.mkv"),"audio recheck");
        SliceType.SelectedIndex=1;
        for(int i=0;i<200 && probingCopy;i++) await Task.Delay(50);
        Check(!probingCopy && Fast.IsVisible==Fast.IsEnabled && (Fast.IsVisible || CopyStatus.IsVisible),"ordinary split checks the selected streams");
        SliceType.SelectedIndex=0;
        Files.UnselectAll();
        Files.SelectedIndex=2;
        Manage(RemoveAssets,new());
        Check(assets.Count==2 && Files.SelectedItems.Count==1 && Fast.IsEnabled,"remove incompatible");
        Manage(new Button{Tag="3"},new());
        ResetPage(this,new());
        Nav.SelectedIndex=0;
    }
}
