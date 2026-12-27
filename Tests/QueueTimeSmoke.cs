using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Studio;
public partial class MainWindow
{
    async Task QueueTimeSmoke(string folder, Action<string> capture)
    {
        void Check(bool ok,string label)
        {
            if(!ok)throw new Exception(label);
            File.AppendAllText(Path.Combine(folder,"checks.txt"),label+"\n");
        }
        var result=Path.Combine(folder,"result.txt");
        var output=Path.Combine(folder,"out");
        if(queue.Count>0)
        {
            Check(queue.Count==2 && queue.All(e=>e.State=="等待中" && e.Fraction==0) && !running,"restore waiting");
            Check(!Directory.Exists(output)||!Directory.EnumerateFileSystemEntries(output).Any(),"partial files removed");
            File.WriteAllText(result,"PASS queue restored");
            Close();return;
        }
        var eta=new TaskEstimate();
        Check(eta.Remaining(0,0).Contains("估算") && eta.Remaining(4,.1).Contains("估算") &&
              eta.Remaining(8,.3)=="预计剩余 00:00:14","estimate after setup");
        Check(eta.Remaining(10,0).Contains("估算") && eta.Remaining(11,.1).Contains("估算") &&
              eta.Remaining(19,.3)=="预计剩余 00:00:28","fallback");
        Check(eta.Remaining(20,1).Contains("收尾") && TaskEstimate.Duration(90061)=="25:01:01","end and long task");
        Output.Text=output;Nav.SelectedIndex=1;Device.SelectedIndex=1;
        Enqueue(AddQueueButton,new());
        Nav.SelectedIndex=0;Enqueue(AddQueueButton,new());
        Check(queue.Count==2,"two jobs");
        Nav.SelectedIndex=4;StartQueue(this,new());
        for(int i=0;i<200 && running && !queue[0].Info.Contains("预计剩余");i++)await Task.Delay(100);
        Check(running && queue[0].Info.Contains("预计剩余"),queue[0].Info);
        foreach(bool night in new[]{false,true})
        {
            if(dark!=night)ThemeClick(this,new());
            UpdateLayout();
            var row=(ListBoxItem)Tasks.ItemContainerGenerator.ContainerFromIndex(0);
            Check(row.IsSelected && Equals(row.Background,FindResource("BlueSoft")),"selection dark="+night);
            capture(night?"queue-night":"queue-day");
        }
        void TryExit(bool confirm)
        {
            bool seen=false;
            Dispatcher.InvokeAsync(()=>{
                var dialog=OwnedWindows.OfType<PromptDialog>().Single();
                seen=dialog.Details.Text.Contains("从头");
                dialog.DialogResult=confirm;
            },DispatcherPriority.ApplicationIdle);
            Close();
            Check(seen && running && closing==confirm,"close confirm="+confirm);
        }
        TryExit(false);
        await Task.Delay(300);
        Check(running && queue[0].State=="处理中" && current?.IsCancellationRequested==false,"kept processing");
        TryExit(true);
        File.WriteAllText(result,"PASS stop and exit");
    }
}
