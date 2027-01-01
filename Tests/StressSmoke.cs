using System.Diagnostics;
using System.IO;
using System.Windows.Controls;
using VideoEngine;

namespace Studio;
public partial class MainWindow
{
    async Task QueueStress(string root)
    {
        var timer=Stopwatch.StartNew();
        var sounds=new List<string>();
        playTone=sounds.Add;
        // Keep manual auditions in the visible test window out of the automatic batch assertion.
        Tone.IsEnabled = Audition.IsEnabled = false;
        using var self=Process.GetCurrentProcess();
        var log=Path.Combine(root,"stress.txt");
        void Note(string message)=>File.AppendAllText(log,$"{timer.Elapsed.TotalSeconds:F1}s {message}\n");
        void Sample(int done)
        {
            self.Refresh();
            Note($"done={done} privateMiB={self.PrivateMemorySize64/1048576} managedMiB={GC.GetTotalMemory(false)/1048576} handles={self.HandleCount} peakWorkingMiB={self.PeakWorkingSet64/1048576}");
        }
        string original=assets.Single().Path;
        if(new FileInfo(original).Length>2000000)throw new Exception("请用 Tests 生成的小样本");
        assets.Clear();
        string inputs=Directory.CreateDirectory(Path.Combine(root,"输入")).FullName;
        for(int i=1;i<=100;i++) File.Copy(original,Path.Combine(inputs,$"第 {i:D3} 集.mkv"));
        await Import([inputs]);
        if(assets.Count!=100)throw new Exception("导入数量错误");
        Note("imported 100");
        Output.Text=Path.Combine(root,"结果");
        Nav.SelectedIndex=2;
        Start.Text="0.4";End.Text="2.4";
        SizeTarget.SelectedIndex=2;
        Device.SelectedIndex=0;
        AudioRule.SelectedIndex=3;
        CheckFiles(assets);
        SyncSelected(this,new());
        var remaining=assets.Skip(20).ToArray();
        foreach(var asset in remaining)assets.Remove(asset);
        Enqueue(AddQueueButton,new());
        if(queue.Count!=20)throw new Exception("首批入队错误");
        foreach(var asset in remaining)assets.Add(asset);
        Enqueue(AddQueueButton,new());
        if(!Status.Text.Contains("已加入 80 项，已跳过 20 项"))throw new Exception(Status.Text);
        Note(Status.Text);
        Enqueue(AddQueueButton,new());
        if(!Status.Text.Contains("无需重复") || ActiveJobKeys().Count!=100)throw new Exception("整批去重失败");
        Note(Status.Text);
        if(queue.Count!=100||QueueCount.Text!="99+"||!RunAllButton.IsEnabled)throw new Exception("队列数量错误");
        var first=queue.First().Job;
        if(first.Bitrate<=0 || queue.Any(q=>q.Job.Bitrate!=first.Bitrate))
            throw new Exception("批量裁剪未应用相同素材的目标码率");
        Note($"70% target: {first.Bitrate} kbps");
        queue.Insert(0,new Entry(first with{Files=[Path.Combine(root,"已移除.mp4")]}));
        Nav.SelectedIndex=QueueTab;
        StartQueue(this,new());
        Pause(this,new());
        while(running)await Task.Delay(100);
        if(sounds.Count!=0)throw new Exception("暂停时不应响铃");
        if(!PauseButton.IsEnabled||!Equals(PauseButton.Content,"继续队列")||queue[0].State!="失败"||queue[1].State!="等待中")throw new Exception("暂停或错误恢复失败");
        Pause(this,new());
        int next=0;
        while(running)
        {
            int count=queue.Count(q=>q.State=="已完成");
            if(count>=next){Sample(count);next+=10;}
            await Task.Delay(150);
        }
        Sample(100);
        Note("automatic notifications: "+string.Join(",",sounds));
        if(!sounds.SequenceEqual(new[]{"warning"}))throw new Exception("批量任务结束应仅提醒一次失败");
        if(queue.Skip(1).Any(q=>q.State!="已完成"))throw new Exception(queue.Skip(1).First(q=>q.State!="已完成").Info);
        if(queue.Skip(1).Select(q=>q.Result).Distinct().Count()!=100)throw new Exception("重复输出");
        var persisted=store.Load<Entry[]>("queue")!;
        if(persisted.Count(q=>q.State=="已完成")!=100)throw new Exception("队列恢复错误");
        foreach(var item in persisted.Skip(1)){
            var file=item.Result;
            var src=await processor.Inspect(file);
            if(src.Audio.Single().Language!="chi"||Math.Abs(src.Duration-2)>.12)throw new Exception("语言或时长错误");
            var si=new ProcessStartInfo("ffmpeg"){CreateNoWindow=true,UseShellExecute=false,ArgumentList={"-nostdin","-v","error","-xerror","-i",file,"-map","0:v","-map","0:a","-f","null","-"}};
            using var p=Process.Start(si)!;
            await p.WaitForExitAsync();
            if(p.ExitCode!=0)throw new Exception("输出解码失败");
        }
        Note("PASS 100 decoded, SQLite restored");
        File.WriteAllText(Path.Combine(root,"result.txt"),"PASS 100 queued, encoded, decoded");
    }
}
