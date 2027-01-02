using System.IO;
using VideoEngine;

namespace Studio;

public partial class MainWindow
{
    async Task QueueAppendSmoke(string folder, Action<string> capture)
    {
        var errors = new List<string>();
        void Check(bool ok, string message) { if (!ok) errors.Add(message); }
        async Task Drain()
        {
            for (int i = 0; running && i < 600; i++) await Task.Delay(50);
            if (running) throw new Exception("队列超时");
        }
        playTone = _ => {};
        var source = assets.Single().Source;
        var older = new Job { Files = [source.Path], Output = Path.Combine(folder,"other"), Fast = true };
        SubmitJobs([older], false, CurrentPage);
        Nav.SelectedIndex = CaptionTab;
        ExistingMode.IsChecked = true;
        Output.Text = Path.Combine(folder,"out");
        string device = Environment.GetEnvironmentVariable("VTOOL_QUEUE_DEVICE") ?? "cpu";
        Device.SelectedIndex = Array.IndexOf(available, device);
        if (Device.SelectedIndex < 0) throw new Exception("设备不可用 " + device);
        Fallback.IsChecked = false;
        Quality.SelectedIndex = 3;
        await SubmitCaptions(StartCaptions);
        Check(running && queue.Count == 2 && queue[1].Job.Quality == 22, "标准烧录启动");
        Nav.SelectedIndex = CaptionTab;
        Quality.SelectedIndex = 1;
        await SubmitCaptions(AddCaptions);
        await SubmitCaptions(AddCaptions);
        Check(running && queue.Count == 3 && queue[2].Job.Quality == 18, "追加高画质并去重");
        Quality.SelectedIndex = 2;
        await SubmitCaptions(AddCaptions);
        Check(queue.Count == 4 && queue[3].Job.Quality == 20 && queue[3].Settings.Contains("较高画质 20"), "中间档位");
        Quality.SelectedIndex = 4;
        await SubmitCaptions(AddCaptions);
        Check(queue.Count == 5 && queue[4].Job is { Quality: 25, Bitrate: 0 } &&
            queue[4].Settings.Contains("均衡压缩 25"), "均衡压缩烧录");
        Check(queue[2].SourceText.Contains($"原片 {source.Video.Width}×{source.Video.Height}") &&
            queue[2].OutputText.Contains($"→  输出 {source.Video.Width}×{source.Video.Height}  ·  高画质 18"), "原片与输出档位");
        Check(StartCaptions.IsEnabled && PauseButton.IsEnabled && RunAllButton.IsEnabled, "运行时操作不可用");
        Nav.SelectedIndex = QueueTab;
        Pause(this, new());
        Check(paused, "暂停");
        Pause(this, new());
        Check(!paused, "当前任务结束前继续");
        Check(queue[2].StateLabel.Contains("自动接续") && queue[0].StateLabel == "等待中", "接续状态");
        var observed = new Dictionary<Entry, VideoRates>();
        foreach (var entry in queue)
            entry.PropertyChanged += (_, _) =>
            {
                if (entry.Rates is { Average: > 0 } rates && entry.State == "处理中")
                    observed[entry] = rates;
            };
        for (int i = 0; running && !observed.ContainsKey(queue[1]) && i < 80; i++) await Task.Delay(25);
        capture("append");
        await Drain();
        Check(queue[0].State == "等待中" && queue.Skip(1).All(t => t.State == "已完成"),
            "自动接续 " + string.Join(" / ",queue.Select(t => t.State + t.Info)));
        var log = new List<string>();
        var restored = store.Load<Entry[]>("queue")!;
        Check(restored.Select(t => t.Settings).SequenceEqual(queue.Select(t => t.Settings)), "恢复任务参数");
        foreach (var entry in queue.Skip(1).Where(t => t.State == "已完成"))
        {
            var actual = (await processor.Inspect(entry.Result)).Video.Kbps;
            observed.TryGetValue(entry, out var rates);
            log.Add($"{entry.Settings} {rates} ffprobe {actual} bytes {new FileInfo(entry.Result).Length} {entry.Info}");
            Check(rates?.Average is int average && rates.Source == Math.Round(source.Video.Kbps) && rates.Target == 0 &&
                Math.Abs(average - actual) < actual * .1 && entry.Job.Device == device, "码率 " + log.Last());
        }
        var split = older with { Fast = false, Mode = Mode.Split, Device = "cpu", Slice = Slice.HlsTs,
            Parameter = "3", Quality = 25, Output = Path.Combine(folder, "hls") };
        int expected = Processor.ExampleKbps(source.Video.Height, split.Quality);
        Nav.SelectedIndex = (int)Mode.Split;
        SubmitJobs([split], true, CurrentPage);
        var slice = queue.Last();
        bool target = false, copy = false;
        slice.PropertyChanged += (_, _) => target |= slice.Rates is { Average: > 0 } r && r.Target == expected
            && slice.OutputText.Contains($"目标 {expected} kbps") && slice.OutputText.Contains("平均");
        queue[0].PropertyChanged += (_, _) => copy |= queue[0].Settings.Contains("输出沿用原片");
        var last = split with { Fast = true, Bitrate = 0, Output = Path.Combine(folder,"direct") };
        Nav.SelectedIndex = (int)Mode.Split;
        Check(StartButton.IsEnabled, "运行中切片启动");
        SubmitJobs([last], true, CurrentPage);
        Pause(this, new());
        await Drain();
        Check(paused && target && slice.State == "已完成" && queue.Last().State == "等待中" &&
            queue[0].State == "等待中", "切片追加与暂停 " + slice.Info);
        Nav.SelectedIndex = (int)Mode.Encode;
        SubmitJobs([older with { Output = Path.Combine(folder,"paused") }], false, CurrentPage);
        Check(paused && !running && queue.Last().StateLabel.EndsWith("已暂停"), "暂停时追加");
        Pause(this, new());
        Check(running && RunAllButton.IsEnabled, "恢复后允许启动全部");
        StartQueue(this, new());
        await Drain();
        Check(copy && queue.All(t => t.State == "已完成"), "扩大范围并完成全部");
        if (errors.Count > 0) throw new Exception(string.Join(" / ",errors));
        File.WriteAllLines(Path.Combine(folder,"result.txt"),["PASS queue append and video rates", .. log]);
    }
}
