using LibVLCSharp.Shared;
using Serilog;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Studio;

public partial class MainWindow
{
    record Playback(int Volume, bool Muted, bool Hardware);
    bool muted, softwareRetry;
    string decoder = "";
    readonly DispatcherTimer seekDelay = new() { Interval = TimeSpan.FromMilliseconds(100) };

    void SetupPreview()
    {
        var saved = store.Load<Playback>("preview") ?? new Playback(80, false, true);
        Volume.Value = Math.Clamp(saved.Volume, 0, 100);
        muted = saved.Muted;
        HardwarePreview.IsChecked = saved.Hardware;
        Volume.ValueChanged += (_, _) => { muted = false; ApplyVolume(); };
        ApplyVolume();
        // VLC calls these events from its own threads. Never reenter the player from a callback.
        player.Playing += (_, _) => Dispatcher.InvokeAsync(() =>
        {
            if (!lifetime.IsCancellationRequested) ApplyVolume();
        });
        vlc.Log += (_, e) =>
        {
            if (e.Module != "avcodec" || !e.Message.Contains("hardware decoding", StringComparison.OrdinalIgnoreCase)) return;
            Dispatcher.InvokeAsync(() =>
            {
                decoder = e.Message;
                HardwarePreview.ToolTip = decoder + "\n取消勾选可强制软件解码";
                Log.Information("预览解码 {Decoder}", decoder);
            });
        };
        HardwarePreview.Click += (_, _) =>
        {
            if (Files.SelectedItem is Asset a)
                OpenPreview(a, Seek.Value, !player.IsPlaying);
        };
        player.EncounteredError += (_, _) => Dispatcher.InvokeAsync(() =>
        {
            if (lifetime.IsCancellationRequested || player.State != VLCState.Error || Files.SelectedItem is not Asset a) return;
            if (!softwareRetry && HardwarePreview.IsChecked == true)
            {
                Status.Text = "预览失败，正在尝试软件解码";
                OpenPreview(a, Seek.Value, true, true);
            }
            else Status.Text = "无法预览此素材，请检查文件是否可用";
        });
        Seek.ValueChanged += (_, _) =>
        {
            if (updating || !player.IsSeekable) return;
            seekDelay.Stop();
            seekDelay.Start();
            Clock.Text = Time(Seek.Value) + " / " + Time(Seek.Maximum);
        };
        seekDelay.Tick += (_, _) => CommitSeek();
        Seek.LostMouseCapture += (_, _) => CommitSeek();
    }

    void CommitSeek()
    {
        if (!seekDelay.IsEnabled) return;
        seekDelay.Stop();
        if (player.IsSeekable) player.Time = (long)(Seek.Value * 1000);
    }

    // Keep letterboxing in WPF so resizing the native video surface cannot leave stale margins.
    void ResizePreview(object sender, SizeChangedEventArgs e) => FitPreview();

    void FitPreview()
    {
        double w = PreviewSurface.ActualWidth, h = PreviewSurface.ActualHeight;
        if (w <= 0 || h <= 0 || Files.SelectedItem is not Asset a) return;
        double ratio = a.Source.Video.DisplayAspect;
        if (ratio <= 0) ratio = w / h;
        View.Width = Math.Min(w, h * ratio);
        View.Height = Math.Min(h, w / ratio);
    }

    void OpenPreview(Asset a, double start, bool paused, bool forceSoftware = false)
    {
        seekDelay.Stop();
        player.Stop();
        FitPreview();
        softwareRetry = forceSoftware;
        decoder = "";
        bool hw = HardwarePreview.IsChecked == true && !forceSoftware;
        HardwarePreview.ToolTip = hw ? "优先使用硬件，解码器不支持时自动回退。取消勾选可强制软件解码。" : "当前使用软件解码";
        player.EnableHardwareDecoding = hw;
        using var media = new Media(vlc, new Uri(a.Path));
        media.AddOption(hw ? ":avcodec-hw=any" : ":avcodec-hw=none");
        if (paused) media.AddOption(":start-paused");
        if (start > 0) media.AddOption(FormattableString.Invariant($":start-time={start:F3}"));
        player.Play(media);
        ApplyVolume();
    }

    void ToggleMute(object sender, RoutedEventArgs e)
    {
        if (Volume.Value == 0) Volume.Value = 50;
        else muted = !muted;
        ApplyVolume();
    }

    void ApplyVolume()
    {
        int level = muted ? 0 : (int)Volume.Value;
        player.Volume = level;
        MuteButton.Content = level switch { 0 => "\uE74F", < 35 => "\uE993", < 70 => "\uE994", _ => "\uE995" };
        MuteButton.ToolTip = level == 0 ? "恢复预览声音" : "静音";
        VolumeLabel.Text = $"{level}%";
    }

    void ArrangePlayback(object sender, SizeChangedEventArgs e)
    {
        bool compact = e.NewSize.Width < 485;
        Grid.SetRow(AudioControls, compact ? 1 : 0);
        Grid.SetColumn(AudioControls, compact ? 0 : 3);
        Grid.SetColumnSpan(AudioControls, compact ? 4 : 1);
        AudioControls.Margin = compact ? new Thickness(0, 4, 0, 0) : default;
    }
}
