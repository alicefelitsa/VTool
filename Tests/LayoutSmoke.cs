using System.Windows;
using System.Windows.Controls;
using System.IO;
using System.Windows.Media;

namespace Studio;

public partial class MainWindow
{
    async Task LayoutCases(Action<string> capture, bool layoutOnly=false)
    {
        var log=Path.Combine(Storage.Home,"layout.txt");
        void Check(bool ok,string label)
        {
            if(!ok) throw new Exception("Layout: "+label);
            File.AppendAllText(log,"PASS "+label+"\n");
        }
        Check(!App.NavigationKey(System.Windows.Input.Key.LeftAlt)&&!App.NavigationKey(System.Windows.Input.Key.RightAlt)
            && App.NavigationKey(System.Windows.Input.Key.Tab)&&App.NavigationKey(System.Windows.Input.Key.Down),"keyboard navigation");
        var ring=FindResource(SystemParameters.FocusVisualStyleKey);
        Check(new Control[]{AddQueueButton,PlayButton,Quality,Start,Seek,(ListBoxItem)Nav.Items[2]}
            .All(c=>ReferenceEquals(c.FocusVisualStyle,ring)),"keyboard ring style");
        var original=(Width,Height);
        var pages=new[]{"encode","split","trim","compose","empty"};
        Rect Box(FrameworkElement c)=>new(c.TranslatePoint(new Point(),this),c.RenderSize);
        void CheckHitArea(System.Windows.Controls.Primitives.ToggleButton box)
        {
            var parent=(FrameworkElement)box.Parent;
            bool Hits(double x)
            {
                var point=box.TranslatePoint(new Point(x,box.ActualHeight/2),parent);
                return parent.InputHitTest(point) is DependencyObject hit && (hit==box || box.IsAncestorOf(hit));
            }
            var label=box.Content.ToString();
            Check(box.IsVisible && Hits(7) && Hits(26),label+" box and text clickable");
            double end=box.DesiredSize.Width-box.Margin.Left-box.Margin.Right;
            var slot=System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(box);
            if(slot.Width-box.Margin.Left-end>6)
                Check(!Hits(end+5),label+" trailing whitespace ignored");
        }
        foreach(bool small in new[]{false,true})
        {
            (Width,Height)=small?(MinWidth,MinHeight):original;
            await Task.Delay(220);
            foreach(string theme in new[]{"light","dark"})
            {
                if(dark!=(theme=="dark")) ThemeClick(this,new());
                Nav.SelectedIndex=CaptionTab;
                UpdateLayout();
                CheckHitArea(GenerateMode);
                CheckHitArea(ExistingMode);
                CheckHitArea(DetectSpeech);
                CheckHitArea(JapaneseModel);
                CheckControlBounds(CaptionPanel,Check);
                if(layoutOnly)
                {
                    CheckListBounds(Nav,Check);
                    assets.Add(new Asset(assets[0].Source));
                    UpdateLayout();
                    CheckListBounds(Files,Check);
                    assets.RemoveAt(assets.Count-1);
                    UpdateLayout();
                    updating=true; // Exercise the slider without starting the seek timer.
                    try { CheckSliderBounds(Seek,Check); }
                    finally { updating=false; }
                    CheckSliderBounds(Volume,Check);
                    CheckCaptionAndDialogBounds(small,Check);
                }
                for(int page=0;page<5;page++)
                {
                    Nav.SelectedIndex=page==4 ? QueueTab : page;
                    UpdateLayout();
                    string id=$"{theme}-{(small?"min":"normal")}-{pages[page]}";
                    CheckControlBounds(Shell,Check);
                    if(page==4) CheckQueueHitArea(Check);
                    if(layoutOnly && page==1 && small) CheckScrollBounds(Check);
                    if(layoutOnly && page is >0 and <4) CheckAlternateBounds(page,Check);
                    if(page<4)
                    {
                        foreach(var box in Sizes.Children.Cast<System.Windows.Controls.Primitives.ToggleButton>().Concat([Fallback,Fast,Encrypt,Burn]))
                            if(box.IsVisible) CheckHitArea(box);
                    }
                    if(page==0)
                    {
                        if(layoutOnly) await CheckPopupBounds(Check);
                        var rules=(AudioRule.SelectedIndex,SubRule.SelectedIndex);
                        AudioRule.SelectedIndex=SubRule.SelectedIndex=5;
                        UpdateLayout();
                        foreach(var box in AudioTracks.Children.Cast<CheckBox>().Concat(SubTracks.Children.Cast<CheckBox>()))
                            CheckHitArea(box);
                        (AudioRule.SelectedIndex,SubRule.SelectedIndex)=rules;
                        UpdateLayout();
                    }
                    var navItem=(ListBoxItem)Nav.Items[Nav.SelectedIndex];
                    var row=(Border)navItem.Template.FindName("Row",navItem);
                    Check(row.Background==FindResource("NavSelected") && navItem.Foreground==FindResource("BlueInk")
                        && row.Background!=FindResource("Hover"),id+" navigation highlight");
                    var icon=Box((FrameworkElement)ToggleRail.Content);
                    Check(Math.Abs(icon.Left-Box(page==4?QueueCard:Work).Left)<=1,id+" title icon alignment");
                    foreach(var panel in new FrameworkElement[]{Work,Options,QueuePage}.Where(p=>p.IsVisible))
                    {
                        var button=Box(UpdateButton);
                        Check(Math.Abs((button.Top-Box(TitleBar).Top)-(Box(panel).Top-button.Bottom))<=1,
                            id+" title spacing "+panel.Name);
                    }
                    if(page is 0 or 1 or 2 or 3)
                    {
                        int selected=SizeTarget.SelectedIndex;
                        Check(SizeTarget.Items.Cast<string>().SequenceEqual(new[]{"不限制","压缩至原片的 90%","压缩至原片的 70%","压缩至原片的 50%","压缩至原片的 30%"}),id+" size options");
                        SizeTarget.SelectedIndex=2;
                        UpdateLayout();
                        Check(Math.Abs(Box(Bitrate).Top-Box(SizeTarget).Top)<1 &&
                            Math.Abs(Bitrate.ActualHeight-SizeTarget.ActualHeight)<1 &&
                            Math.Abs(Bitrate.ActualWidth-SizeTarget.ActualWidth)<=1 &&
                            Math.Abs(Box(SizeTarget).Left-Box(Fps).Left)<1,id+" aligned fields");
                        if(page==1) Check(Math.Abs(HlsSeconds.ActualHeight-HlsFormat.ActualHeight)<1 &&
                            Math.Abs(Box(HlsSeconds).Top-Box(HlsFormat).Top)<1,id+" HLS fields");
                        var sizeLabel=new TextBlock{Text=SizeTarget.Text,FontFamily=SizeTarget.FontFamily,FontSize=SizeTarget.FontSize};
                        sizeLabel.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
                        Check(sizeLabel.Text=="压缩至原片的 70%" && sizeLabel.DesiredSize.Width+32<=SizeTarget.ActualWidth,id+" size fits");
                        capture(id+"-size");
                        SizeTarget.SelectedIndex=selected;
                        UpdateLayout();
                    }
                    capture(id);
                    if(page==0)
                    {
                        SetPlaying(true);
                        Check(ReferenceEquals(PlayButton.Background,FindResource("BlueSoft")) &&
                            Equals(PlayButton.Content,"暂停"),id+" pause theme");
                        SetPlaying(false);
                        Check(ReferenceEquals(PlayButton.Foreground,FindResource("BlueInk")) &&
                            Equals(PlayButton.Content,"播放"),id+" play theme");
                    }
                    if(page==2)
                    {
                        foreach(var (field,button) in new[]{(Start,MarkStart),(End,MarkEnd)})
                        {
                            var a=Box(field);var b=Box(button);
                            Check(Math.Abs(a.Width-b.Width)<1&&Math.Abs(a.Left-b.Left)<1&&b.Top-a.Bottom>=7,id+button.Name);
                        }
                        Check(Box(MarkEnd).Left-Box(MarkStart).Right>=9,id+" gap");
                    }
                    if(page<4)
                    {
                        var toggle=Box(ForceSoftware);
                        Check(toggle.Left-Box(VolumeLabel).Right>=8 && toggle.Right<=Box(PreviewFrame).Right &&
                            toggle.Width>=40 && Box(Seek).Width>55 && !toggle.IntersectsWith(Box(Clock)),
                            id+" decoder button spacing");
                        var firstSection=new FrameworkElement[]{OutputHeader,SliceBox,TrimBox,MixBox}[page];
                        var card=Box(Options);
                        var work=Box(Work);
                        double outerGap=Box(TitleBar).Right-card.Right;
                        Check(Math.Abs(outerGap-16)<=1 && Math.Abs(work.Left-Box(TitleBar).Left-outerGap)<=1 &&
                            Math.Abs(card.Left-work.Right-outerGap)<=1,id+" equal workspace gaps");
                        double inset=Options.Padding.Top+Options.BorderThickness.Top;
                        Check(Math.Abs(Box(firstSection).Top-card.Top-inset)<=1 &&
                            Math.Abs(card.Bottom-Box(StartButton).Bottom-inset)<=1,id+" sidebar insets");
                        if(page==1)Check(Equals(SliceType.SelectedItem,"网络播放（HLS）") && Equals(HlsFormat.SelectedItem,"TS（推荐）") &&
                            HlsSeconds.Text=="6" && HlsOptions.IsVisible && !FileSplitOptions.IsVisible &&
                            Box(HlsSeconds).Left-Box(HlsFormat).Right>=9 &&
                            HlsNote.IsVisible && Fast.IsVisible && Quality.IsEnabled && TargetBox.IsVisible && !FormatRow.IsVisible,id+" HLS TS default");
                        Check(Box(StartButton).Left-Box(AddQueueButton).Right>=9 &&
                            Math.Abs(StartButton.ActualWidth-AddQueueButton.ActualWidth)<1.1,id+" footer");
                    }
                    else
                    {
                        var tools=new[]{RunAllButton,PauseButton,CancelButton,RetryButton,RemoveButton,ClearButton,ClearQueueButton};
                        var list=Box(QueueCard);
                        Check(Math.Abs(list.Left-Box(TitleBar).Left-16)<=1 && Math.Abs(Box(TitleBar).Right-list.Right-16)<=1 &&
                            Math.Abs(Box(RunAllButton).Left-list.Left)<=1 && Math.Abs(Box(OpenButton).Right-list.Right)<=1,
                            id+" queue horizontal alignment");
                        Check(Box(Tone).Right<Box(Audition).Left && Box(Audition).Right<Box(OpenButton).Left
                            && Box(QueueHint).Width>150,id+" tone controls");
                        Check(EmptyQueue.IsVisible&&tools.All(b=>!b.IsEnabled)&&!OpenButton.IsEnabled,id+" disabled");
                        Check(tools.All(b=>Box(b).Right<=ActualWidth&&Box(b).Bottom<Box(Tasks).Top)
                            &&!tools.Any(a=>tools.Any(b=>a!=b&&Box(a).IntersectsWith(Box(b)))),id+" toolbar");
                    }
                }
            }
        }
        if(layoutOnly)return;
        (Width,Height)=original;ThemeClick(this,new());Nav.SelectedIndex=0;
        await Task.Delay(200);
        Output.Text=Storage.Home;
        SizeTarget.SelectedIndex=2;Enqueue(AddQueueButton,new());
        capture("added");
        for(int i=0;i<2;i++)
        {
            ThemeClick(this,new());
            UpdateLayout();
            Check(Equals(AddQueueButton.Background,FindResource("AddedSoft")) &&
                Equals(AddQueueButton.Foreground,FindResource("AddedInk")) &&
                ((SolidColorBrush)AddQueueButton.Background).Color!=((SolidColorBrush)FindResource("BlueSoft")).Color,
                $"distinct confirmation dark={dark}");
        }
        await Task.Delay(3200);
        Check(Equals(AddQueueButton.Content,"加入队列")&&QueueBadge.IsVisible,"feedback timeout");
        Check(Equals(AddQueueButton.Background,FindResource("BlueSoft")) &&
            Equals(AddQueueButton.Foreground,FindResource("BlueInk")),"restore queue colors");
        Nav.SelectedIndex=QueueTab;Tasks.SelectedIndex=0;capture("waiting");
        IEnumerable<DependencyObject> Children(DependencyObject parent)
        {
            for(int k=0;k<VisualTreeHelper.GetChildrenCount(parent);k++)
            {
                var child=VisualTreeHelper.GetChild(parent,k);
                yield return child;
                foreach(var nested in Children(child))yield return nested;
            }
        }
        var label=Children(Tasks).OfType<TextBlock>().Single(t=>t.Name=="StateLabel");
        var progress=Children(Tasks).OfType<ProgressBar>().Single();
        for(int i=0;i<2;i++)
        {
            ThemeClick(this,new());
            foreach(var (state,key) in new[]{("已完成","DoneInk"),("处理中","BlueInk"),("失败","RedInk"),("已取消","Sub"),("等待中","Sub")})
            {
                queue[0].State=state;queue[0].Refresh();UpdateLayout();
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                Check(label.Text==state && Equals(label.Foreground,FindResource(key)) &&
                    progress.IsVisible==(state=="处理中") && Equals(progress.Foreground,FindResource("Brand")),$"badge {state} dark={dark}");
            }
        }
        if(assets.Single().Bytes<2000000)
        {
            StartQueue(this,new());
            while(running)await Task.Delay(100);
            var job=queue.Single();
            Check(job.State=="已完成"&&ClearButton.IsEnabled&&OpenButton.IsEnabled,"target encode");
            var output=new FileInfo(job.Result);
            var src=await processor.Inspect(output.FullName);
            Check(src.Audio.Count()==1&&output.Length<assets.Single().Bytes,"smaller sample with audio");
        }
        RemoveTask(this,new());Nav.SelectedIndex=0;ResetOptions(this,new());
    }
}
