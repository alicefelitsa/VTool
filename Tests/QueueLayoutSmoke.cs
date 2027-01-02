using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using VideoEngine;

namespace Studio;

public partial class MainWindow
{
    async Task QueueLayoutSmoke(Action<string> capture)
    {
        static void Check(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
        }
        static IEnumerable<FrameworkElement> Children(DependencyObject root)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is FrameworkElement element) yield return element;
                foreach (var nested in Children(child)) yield return nested;
            }
        }
        Nav.SelectedIndex = QueueTab;
        CheckQueueHitArea(Check);
        var job = new Job { Files = ["aaa.mp4"], Output = Storage.Home, Codec = "hevc", Format = "mov", Quality = 20 };
        Entry Add(Job task, string state = "等待中")
        {
            var entry = new Entry(task) { State = state, Sizes = new(1920,1080,1920,1080), Rates = new(3662,false,0,null) };
            queue.Add(entry);
            return entry;
        }
        var active = Add(job);
        active.BeginProcessing();
        active.ReportProgress(new(.099,"Intel(R) UHD Graphics 770 · qsv 解码 → hevc_qsv · 4.48x")
            { Device="qsv", Adapter="Intel(R) UHD Graphics 770", Speed="4.48x", Rates=new(3662,false,0,1829) },39,"预计剩余 00:05:52");
        active.Refresh();
        Tasks.SelectedItem = active;
        var hls = Add(job with { Mode=Mode.Split, Slice=Slice.HlsTs, Fast=true });
        var trim = Add(job with { Mode=Mode.Trim, Heights=[720], Bitrate=2100 }, "已完成");
        trim.Info = trim.Result = System.IO.Path.Combine(Storage.Home, "aaa_裁剪.mov");
        trim.Rates = new(3662,true,2100,2078);
        var compose = Add(job with { Mode=Mode.Compose, Files=[new string('长',120)+".mp4","bbb.mp4"] }, "失败");
        compose.Info = "无法打开第二个素材，请检查文件位置。";
        var srt = Add(job with { Captions=new(Recognition:SpeechModel.Fusion) });
        Add(job with { Captions=new(Output:CaptionOutput.Soft) }, "已取消");
        Add(job with { Captions=new(Output:CaptionOutput.Burn), Quality=25 });
        Add(job with { External="aaa.srt", Burn=true });
        Add(job with { Mode=Mode.Split, Slice=Slice.Duration, Heights=[480] });
        RefreshQueueBadge();
        hls.SetWaitingHint("自动接续");
        Check(!EmptyQueue.IsVisible, "empty queue overlay");
        Check(active.Activity=="Intel UHD 770 · QSV  ·  4.48x" && active.Info.Contains("hevc_qsv"), "QSV summary");
        Check(!active.OutputText.Contains("原始") && active.OutputText.Contains("平均 1829 kbps"),"output rate");
        Check(srt.OutputText=="" && srt.SourceText.Contains("智能融合") && hls.OutputText.Contains("沿用原片"),"non-encode tasks");
        Check(compose.SourceText.StartsWith("主视频") && trim.SourceText.Contains("约 3662"),"reference");
        foreach (bool narrow in new[]{false,true})
        {
            Width = narrow ? MinWidth : 1160;
            Height = 780;
            if (dark != narrow) ThemeClick(this,new());
            await Task.Delay(300);
            UpdateLayout();
            capture(narrow ? "compact-dark" : "compact-light");
            var top = (ListBoxItem)Tasks.ItemContainerGenerator.ContainerFromItem(active);
            var next = (ListBoxItem)Tasks.ItemContainerGenerator.ContainerFromItem(hls);
            var inset = top.TranslatePoint(new Point(), QueueCard);
            Check(inset.X is >= 9 and <= 12 && Math.Abs(inset.X - inset.Y) <= 1.5 &&
                QueueCard.Padding.Left == QueueCard.Padding.Right && QueueCard.Padding.Top == QueueCard.Padding.Bottom,
                $"queue inset {inset}");
            double bottom = top.TranslatePoint(new Point(0,top.ActualHeight),Tasks).Y;
            double gap = next.TranslatePoint(new Point(),Tasks).Y - bottom;
            Check(gap>=5 && ItemsControl.ContainerFromElement(Tasks, Tasks.InputHitTest(new Point(30,bottom+gap/2)) as DependencyObject)==null,"task gap");
            foreach (var entry in queue)
            {
                Tasks.ScrollIntoView(entry);
                UpdateLayout();
                var row = (ListBoxItem)Tasks.ItemContainerGenerator.ContainerFromItem(entry);
                FrameworkElement Part(string name) => Children(row).First(x=>x.Name==name);
                var card = (Border)Part("TaskCard");
                Check(card.BorderThickness.Left==1 && Equals(card.BorderBrush,FindResource(row.IsSelected ? "QueueSelectedLine" : "Line")),"task border");
                Check(Part("ActiveProgress").IsVisible==(entry==active) && Part("ProgressDetails").IsVisible==(entry==active),"progress");
                Check(Part("TaskNotice").IsVisible==(entry==compose),"error visibility");
                Check(Part("TaskTitle").ActualWidth>0 && Part("TaskFormat").ActualWidth>0,"header");
                double lineGap = Part("TaskSource").TranslatePoint(new Point(),row).Y -
                    Part("TaskTitle").TranslatePoint(new Point(0,Part("TaskTitle").ActualHeight),row).Y;
                Check(Part("Comparison").Margin.Top == 8 && Math.Abs(lineGap-8) <= 1,
                    $"task line spacing {lineGap}");
                var body = Part("TaskBody");
                double above = body.TranslatePoint(new Point(),card).Y - card.BorderThickness.Top;
                double below = card.ActualHeight - body.TranslatePoint(new Point(0,body.ActualHeight),card).Y - card.BorderThickness.Bottom;
                Check(card.Padding == new Thickness(10) && Math.Abs(above-10) <= 1 && Math.Abs(below-10) <= 1,
                    $"task padding {above}/{below}");
                Check(Part("TaskFormat").TranslatePoint(new Point(Part("TaskFormat").ActualWidth,0),row).X <
                    Part("StateLabel").TranslatePoint(new Point(),row).X,"header overlap");
                Check(Part("TaskBody").ToolTip is ToolTip && Part("Comparison").ActualWidth<=row.ActualWidth,"details");
                if (entry==active || entry==trim)
                {
                    var tip = (ToolTip)Part("TaskBody").ToolTip;
                    tip.PlacementTarget = Part("TaskBody");
                    tip.IsOpen = true;
                    await Task.Delay(80);
                    Check(Children(tip).OfType<TextBlock>().Any(x=>x.Text.Contains(entry==active ? "hevc_qsv" : trim.Result)),"full details");
                    tip.IsOpen = false;
                }
                if (!narrow) Check(row.ActualHeight <= (entry==active ? 105 : entry==compose ? 90 : 70),entry.Name+" height "+row.ActualHeight);
            }
            Tasks.ScrollIntoView(active);
        }
        active.ReportProgress(new(.5,"硬件处理失败，切换 CPU"),50,"正在估算剩余时间…");
        Check(active.Activity.Contains("切换 CPU"), "fallback");
        active.ReportProgress(new(.6,"CPU 解码 → libx264") { Device="cpu",Speed="2x" },60,"预计剩余 00:00:40");
        Check(active.Activity.StartsWith("CPU") && !active.Activity.Contains("QSV"), "stale hardware");
        active.State = "已完成";
        active.Refresh();
        UpdateLayout();
        var finished = (ListBoxItem)Tasks.ItemContainerGenerator.ContainerFromItem(active);
        Check(Children(finished).All(c=>c.Name!="ProgressDetails" || !c.IsVisible),"stale progress");
        // A virtualized row formerly retained the widest cached item after a resize.
        for (int i = 0; i < 25; i++) Add(job with { Files=[new string('长', 90)+i+".mp4"] });
        Width = 1160;
        Height = 780;
        UpdateLayout();
        Tasks.ScrollIntoView(queue.Last());
        await Task.Delay(180);
        Width = MinWidth;
        Height = MinHeight;
        await Task.Delay(300);
        UpdateLayout();
        var visible = Children(Tasks).OfType<ListBoxItem>()
            .Where(item => item.TranslatePoint(new Point(), Tasks).Y >= 0 && item.TranslatePoint(new Point(), Tasks).Y < Tasks.ActualHeight).ToList();
        Check(visible.Count >= 3 && visible.All(item =>
            item.ActualWidth <= Tasks.ActualWidth && Children(item).OfType<TextBlock>().Single(x=>x.Name=="StateLabel")
                .TranslatePoint(new Point(), Tasks).X < Tasks.ActualWidth - 20), "queue resize while scrolled");
        queue.Clear();
        RefreshQueueBadge();
    }
}
