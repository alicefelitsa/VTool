using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Studio;

public partial class MainWindow
{
    static void CheckListBounds(ListBox list, Action<bool,string> check)
    {
        DependencyObject? RowAt(double x,double y) => list.InputHitTest(new Point(x,y)) is DependencyObject hit
            ? ItemsControl.ContainerFromElement(list,hit) : null;
        double last=0;
        for(int i=0;i<list.Items.Count;i++)
        {
            var item=(ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(i);
            var row=(Border)item.Template.FindName("Row",item);
            var rect=new Rect(row.TranslatePoint(new Point(),list),row.RenderSize);
            double x=rect.Left+rect.Width/2, y=rect.Top+rect.Height/2;
            check(RowAt(x,y)==item && RowAt(rect.Right-5,y)==item,list.Name+" row "+i);
            check(RowAt(x,(last+rect.Top)/2)==null && RowAt(rect.Right-1,rect.Top+1)==null,
                list.Name+" gap and corner "+i);
            last=rect.Bottom;
        }
        check(list.ActualHeight>last && RowAt(20,(last+list.ActualHeight)/2)==null,list.Name+" below rows");
    }

    static void CheckSliderBounds(Slider slider, Action<bool,string> check)
    {
        var track=(Track)slider.Template.FindName("PART_Track",slider);
        var thumb=track.Thumb;
        bool Hits(double x,double y) => slider.InputHitTest(new Point(x,y))!=null;
        var mid=slider.ActualHeight/2;
        var width=slider.ActualWidth;
        var saved=slider.Value;
        foreach(double fraction in new[]{0,.5,1})
        {
            slider.Value=slider.Maximum*fraction;
            slider.UpdateLayout();
            var center=thumb.TranslatePoint(new Point(thumb.ActualWidth/2,thumb.ActualHeight/2),slider);
            check(slider.IsMoveToPointEnabled && Hits(2,mid) && Hits(width-2,mid),slider.Name+" track ends");
            check(slider.InputHitTest(center) is DependencyObject hit && thumb.IsAncestorOf(hit) &&
                Hits(center.X,center.Y-4) && Hits(center.X,center.Y+4),slider.Name+" thumb");
            check(!Hits(center.X,center.Y-8) && !Hits(center.X,center.Y+8),slider.Name+" above and below thumb");
            foreach(double x in new[]{width*.25,width*.75})
                check(Hits(x,mid) && !Hits(x,mid-4) && !Hits(x,mid+4),slider.Name+" track without whitespace");
            var before=slider.Value;
            thumb.RaiseEvent(new DragDeltaEventArgs(fraction==1 ? -8 : 8,0){ RoutedEvent=Thumb.DragDeltaEvent });
            check(fraction==1 ? slider.Value<before : slider.Value>before,slider.Name+" drag");
        }
        slider.Value=saved;
        slider.UpdateLayout();
    }

    void CheckScrollBounds(Action<bool,string> check)
    {
        var viewer=((DockPanel)Options.Child).Children.OfType<ScrollViewer>().Single();
        var bar=(ScrollBar)viewer.Template.FindName("PART_VerticalScrollBar",viewer);
        var track=(Track)bar.Template.FindName("PART_Track",bar);
        check(bar.IsVisible && viewer.ScrollableHeight>0,"settings scrollbar visible");
        foreach(bool bottom in new[]{false,true})
        {
            viewer.ScrollToVerticalOffset(bottom ? viewer.ScrollableHeight : 0);
            UpdateLayout();
            var page=bottom ? track.DecreaseRepeatButton : track.IncreaseRepeatButton;
            var middle=page.TranslatePoint(new Point(page.ActualWidth/2,page.ActualHeight/2),bar);
            check(bar.InputHitTest(middle) is DependencyObject hit && page.IsAncestorOf(hit),"scrollbar paging");
            check(page.Opacity>0 && bar.InputHitTest(new Point(.5,middle.Y))==null &&
                bar.InputHitTest(new Point(bar.ActualWidth-.5,middle.Y))==null,"only visible scrollbar track");
            var thumb=track.Thumb;
            var grip=thumb.TranslatePoint(new Point(thumb.ActualWidth/2,thumb.ActualHeight/2),bar);
            check(bar.InputHitTest(grip) is DependencyObject target && thumb.IsAncestorOf(target),"scrollbar thumb");
            double before=viewer.VerticalOffset;
            ((RoutedCommand)page.Command).Execute(null,page);
            UpdateLayout();
            check(bottom ? viewer.VerticalOffset<before : viewer.VerticalOffset>before,"scrollbar page command");
        }
        viewer.ScrollToTop();
        UpdateLayout();
    }

    static void CheckControlBounds(DependencyObject root, Action<bool,string> check)
    {
        // Probe from each parent so even scrolled fields are tested in their layout coordinates.
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
        {
            var child=VisualTreeHelper.GetChild(root,i);
            if(child is not UIElement { IsVisible:true } element)continue;
            if(element is not (Button or TextBox or ComboBox or ToggleButton { Name:"ForceSoftware" }))
            {
                CheckControlBounds(child,check);
                continue;
            }
            var control=(Control)element;
            var parent=(UIElement)root;
            bool Hit(double x,double y) =>
                parent.InputHitTest(control.TranslatePoint(new Point(x,y),parent)) is DependencyObject target &&
                (target==control || control.IsAncestorOf(target));
            var w=control.ActualWidth;
            var h=control.ActualHeight;
            var id=control.GetType().Name+" "+control.Name;
            if(!control.IsEnabled)
            {
                check(!Hit(w/2,h/2),id+" disabled");
                continue;
            }
            check(Hit(w/2,h/2) && Hit(w-(control.Name=="PickVideo" ? 12 : 5),h/2),id+" inside");
            check(!Hit(-1,h/2) && !Hit(w+1,h/2) && !Hit(w/2,-1) && !Hit(w/2,h+1),id+" outside");
            const double p=1.25;
            check(!Hit(p,p) && !Hit(w-p,p) && !Hit(p,h-p) && !Hit(w-p,h-p),id+" corners");
        }
    }

    async Task CheckPopupBounds(Action<bool,string> check)
    {
        var selected=Fps.SelectedIndex;
        Fps.IsDropDownOpen=true;
        try
        {
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var popup=(Popup)Fps.Template.FindName("PART_Popup",Fps);
            var menu=popup.Child;
            var item=(ComboBoxItem)Fps.ItemContainerGenerator.ContainerFromIndex(0);
            var center=item.TranslatePoint(new Point(15,item.ActualHeight/2),menu);
            DependencyObject? At(Point point) => menu.InputHitTest(point) is DependencyObject hit
                ? ItemsControl.ContainerFromElement(Fps,hit) : null;
            check(popup.IsOpen && At(center)==item,"dropdown option");
            check(At(new Point(2,center.Y))==null && At(new Point(center.X,2))==null &&
                At(new Point(center.X,menu.RenderSize.Height-2))==null,"dropdown padding");
        }
        finally { Fps.IsDropDownOpen=false; }
        check(Fps.SelectedIndex==selected,"dropdown selection preserved");
    }

    void CheckQueueHitArea(Action<bool,string> check)
    {
        var entry=new Entry(new VideoEngine.Job { Files=[assets.First().Path], Output=Storage.Home });
        queue.Add(entry);
        Tasks.SelectedItem=entry;
        UpdateLayout();
        var row=(ListBoxItem)Tasks.ItemContainerGenerator.ContainerFromItem(entry);
        var inside=row.TranslatePoint(new Point(30,row.ActualHeight/2),Tasks);
        var blank=new Point(30,Tasks.ActualHeight-10);
        Entry? Target(Point point,MouseButton button=MouseButton.Left) =>
            ResultTarget(Tasks,new MouseButtonEventArgs(Mouse.PrimaryDevice,0,button)
                { RoutedEvent=Control.MouseDoubleClickEvent, Source=Tasks.InputHitTest(point) });
        check(Tasks.InputHitTest(blank)!=null && Target(blank)==null,"ignore empty queue space");
        check(Target(inside)==entry && Target(inside,MouseButton.Right)==null,"only left double-click on task");
        check(ResultTarget(OpenButton,new RoutedEventArgs(Button.ClickEvent,OpenButton))==entry,"open output button");
        CheckControlBounds(QueuePage,check);
        var other=new Entry(entry.Job);
        queue.Add(other);
        Tasks.SelectedItem=other;
        check(Target(inside)==null,"ignore a row different from selection");
        Tasks.SelectAll();
        check(Target(inside)==null,"ignore multiple selected rows");
        queue.Remove(other);
        queue.Remove(entry);
    }

    void CheckCaptionAndDialogBounds(bool small, Action<bool,string> Check)
    {
        string key=assets.First().Key;
        drafts[key]=("test.srt",[new(0,1000,"测试\n字幕")]);
        RefreshCaptions();
        CaptionFormat.SelectedIndex=2;
        UpdateLayout();
        Check(CueText.IsVisible && CueText.Text.Contains("字幕"),"multiline subtitles");
        CheckControlBounds(CueEditor,Check);
        CheckControlBounds(CaptionOutputHost,Check);
        CaptionFormat.SelectedIndex=0;
        drafts.Remove(key);
        RefreshCaptions();
        if(!small)
        {
            var offer=new ReleaseUpdate(new Version(99,0,0),"https://example.invalid/test.zip",new string('a',64),1024);
            foreach(Window dialog in new Window[]{PromptDialog.ClearTasks(1),new UpdateDialog(offer)})
            {
                dialog.ShowActivated=false;
                dialog.Opacity=0;
                dialog.Show();
                try { dialog.UpdateLayout(); CheckControlBounds(dialog,Check); }
                finally { dialog.Close(); }
            }
        }
    }

    void CheckAlternateBounds(int page, Action<bool,string> Check)
    {
        void Alternate(Control control,Action change)
        {
            change();
            UpdateLayout();
            Check(control.IsVisible,"show "+control.Name);
            CheckControlBounds(Options,Check);
        }
        if(page==1)
        {
            Alternate(Parameter,()=>SliceType.SelectedIndex=1);
            SliceType.SelectedIndex=0;
        }
        if(page==2)
        {
            Alternate(Crop,()=>ToggleAdvanced(this,new()));
            ToggleAdvanced(this,new());
        }
        if(page==3)
        {
            Alternate(EndClip,()=>LayoutMode.SelectedIndex=1);
            Alternate(Percent,()=>LayoutMode.SelectedIndex=2);
            LayoutMode.SelectedIndex=0;
        }
        UpdateLayout();
    }
}
