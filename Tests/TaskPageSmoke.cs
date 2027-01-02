using System.IO;
using System.Windows;
using VideoEngine;

namespace Studio;

public partial class MainWindow
{
    // A directory of at least five short, HLS-compatible MP4 clips.
    async Task TaskPageSmoke(string samples, string folder)
    {
        static void Check(bool ok, string reason)
        {
            if (!ok) throw new Exception(reason);
        }
        for (int i = 0; !Device.IsEnabled && i < 200; i++) await Task.Delay(100);
        Volume.Value = 0;
        playTone = _ => { };
        Output.Text = folder;
        var paths = Directory.GetFiles(samples, "*.mp4").Order().ToArray();
        Check(paths.Length >= 5, "missing samples");
        string[] labels = ["开始转码", "开始切片", "开始裁剪", "开始合成", "开始生成字幕"];
        foreach (int tab in new[] { 1, 2, 3, 4, 0 })
        {
            Nav.SelectedIndex = tab;
            Nav.SelectedIndex = QueueTab;
            await Import([paths[tab]]);
            var button = tab == CaptionTab ? StartCaptions : StartButton;
            Check(Nav.SelectedIndex == tab && Equals(button.Content, labels[tab]), $"queue drop {tab}");
            if (tab != CaptionTab) continue;
            ExistingMode.IsChecked = true;
            Check(Equals(button.Content, "开始烧录字幕"), "existing subtitle action");
            GenerateMode.IsChecked = true;
        }
        assets.Clear();
        Nav.SelectedIndex = 1;
        await Import(paths);
        Files.SelectedItem = assets[4];
        CheckFiles(assets);
        Fast.IsChecked = true;
        RefreshOptions();
        Check(IsHls && Fast.IsEnabled && ApplyParameters.IsVisible, "direct HLS");
        var split = CurrentPage;
        var valid = new Job { Files = [paths[0]], Output = folder, Mode = Mode.Split, Slice = Slice.HlsTs };
        var wrong = valid with { Mode = Mode.Encode };
        SubmitJobs([valid, wrong], true, split);
        Nav.SelectedIndex = 0;
        SubmitJobs([valid], false, split);
        Check(queue.Count == 0 && !running && submissionErrors.Count == 2 &&
            submissionErrors.All(s => s.Contains(PageMismatch)), "mismatch must reject the whole batch");
        Nav.SelectedIndex = 1;
        int confirmations = 0;
        string? action = null;
        EventManager.RegisterClassHandler(typeof(PromptDialog), LoadedEvent, new RoutedEventHandler((sender, _) =>
        {
            if (sender is not PromptDialog dialog || dialog.Title == "任务未加入队列") return;
            dialog.Dispatcher.BeginInvoke(() =>
            {
                if (dialog.BatchOptions.IsVisible)
                {
                    action = dialog.ConfirmButton.Content.ToString();
                    dialog.UseShared.IsChecked = true;
                }
                if (dialog.ApplyScope.IsVisible) confirmations++;
                dialog.DialogResult = true;
            });
        }));
        bool AllDirect() => queue.Count == paths.Length && queue.All(entry =>
            entry.Job is { Mode: Mode.Split, Slice: Slice.HlsTs, Fast: true, Parameter: "6" } &&
            entry.Parameters == "HLS · 原画直切");
        await EnqueueVideo(true);
        for (int i = 0; running && i < 600; i++) await Task.Delay(100);
        Check(action == "开始切片" && AllDirect() && queue.All(x => x.State == "已完成"), "start shared HLS");
        queue.Clear();
        await Import([paths[0]]);
        Check(CurrentPage == split && Files.SelectedItem == assets[4], "keep reference after queue drop");
        action = null;
        await ApplyToChecked();
        await EnqueueVideo(false);
        Check(confirmations == 1 && action == null && AllDirect(), "apply before enqueue");
    }
}
