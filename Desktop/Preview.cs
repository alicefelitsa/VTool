using LibVLCSharp.Shared;
using Serilog;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Studio;

public partial class MainWindow
{
    record Playback(int Volume, bool Muted, bool Hardware);
    bool muted, softwareRetry;
    long? pendingPausedSeek;
    string decoder = "";
    readonly DispatcherTimer seekDelay = new() { Interval = TimeSpan.FromMilliseconds(100) };

    static bool StartsControlNavigation(Key key, ModifierKeys modifiers, bool list, bool combo)
    {
        if (key == Key.Tab) return true;
        if (!list && !combo) return false;
        if (key is Key.Home or Key.End or Key.PageUp or Key.PageDown) return true;
        if (combo && key == Key.F4) return modifiers == ModifierKeys.None;
        if (list && key == Key.A && modifiers == ModifierKeys.Control) return true;
        if (combo && modifiers == ModifierKeys.Alt && key is Key.Up or Key.Down) return true;
        return list && (modifiers & (ModifierKeys.Shift | ModifierKeys.Control)) != 0 &&
            key is Key.Space or Key.Up or Key.Down or Key.Left or Key.Right;
    }

    void SetupPreview()
    {
        bool keyboardNavigation = false;
        // Mouse selection leaves the ListBoxItem focused even on pages without a player.
        Nav.PreviewKeyDown += (_, e) =>
        {
            if (!keyboardNavigation && Keyboard.Modifiers == ModifierKeys.None && e.Key is Key.Up or Key.Down)
                e.Handled = true;
        };
        PreviewMouseDown += (_, _) =>
        {
            keyboardNavigation = false;
            // Clicking non-focusable background normally leaves the text caret active.
            if (PlayerPanel.IsVisible && !CropEditor.IsVisible && Files.SelectedItem is Asset &&
                Keyboard.FocusedElement is TextBox { IsMouseOver: false })
                PlayButton.Focus();
        };
        PreviewKeyDown += (_, e) =>
        {
            // Keep navigation keys with the list or menu after releasing Shift/Ctrl or closing a popup.
            var focus = Keyboard.FocusedElement;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (StartsControlNavigation(key, Keyboard.Modifiers, Files.IsKeyboardFocusWithin, focus is ComboBox or ComboBoxItem))
                keyboardNavigation = true;
            if (e.Handled || Keyboard.Modifiers != ModifierKeys.None || !PlayerPanel.IsVisible ||
                CropEditor.IsVisible || Files.SelectedItem is not Asset ||
                focus is TextBox or ComboBoxItem or ComboBox { IsDropDownOpen: true }) return;
            if (keyboardNavigation && !IsKeyboardFocused)
            {
                // Tab gives buttons their normal activation and each slider its own axes.
                if (Seek.IsKeyboardFocusWithin)
                    key = key switch { Key.Up => Key.Right, Key.Down => Key.Left, _ => key };
                else if (Volume.IsKeyboardFocusWithin)
                    key = key switch { Key.Right => Key.Up, Key.Left => Key.Down, _ => key };
                else if (!PlayButton.IsKeyboardFocusWithin) return;
            }
            switch (key)
            {
                case Key.Space:
                    // Consume repeats too, so a held key cannot toggle the focused button.
                    e.Handled = true;
                    if (!e.IsRepeat) Play(this, e);
                    return;
                case Key.Left:
                case Key.Right:
                    // Leave a decodable frame at the end when seeking while paused.
                    Seek.Value = Math.Clamp(Seek.Value + (key == Key.Left ? -5 : 5), 0, Math.Max(0, Seek.Maximum - .1));
                    break;
                case Key.Up:
                case Key.Down:
                    if (muted)
                    {
                        if (key == Key.Down) break; // Keep the saved level for unmute.
                        muted = false;
                        Volume.Value = 5;
                        ApplyVolume(); // ValueChanged does not fire if the saved level was 5.
                    }
                    else Volume.Value = Math.Clamp(Volume.Value + (key == Key.Up ? 5 : -5), 0, 100);
                    break;
                default: return;
            }
            e.Handled = true;
        };
        View.SizeChanged += (_, _) => QueuePreviewClip();
        View.IsVisibleChanged += (_, _) => QueuePreviewClip();
        DpiChanged += (_, _) => QueuePreviewClip();
        var saved = store.Load<Playback>("preview") ?? new Playback(80, false, true);
        Volume.Value = Math.Clamp(saved.Volume, 0, 100);
        muted = saved.Muted;
        ForceSoftware.IsChecked = !saved.Hardware;
        Volume.ValueChanged += (_, _) => { muted = false; ApplyVolume(); };
        ApplyVolume();
        // Some decoders ignore start-time until their first paused frame is ready.
        player.Paused += (_, _) => Dispatcher.InvokeAsync(() =>
        {
            if (lifetime.IsCancellationRequested || pendingPausedSeek is not long target ||
                player.State != VLCState.Paused || !player.IsSeekable) return;
            pendingPausedSeek = null;
            player.Time = target;
        });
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
                Log.Information("预览解码 {Decoder}", decoder);
            });
        };
        ForceSoftware.Checked += SwitchDecoder;
        ForceSoftware.Unchecked += SwitchDecoder;
        void SwitchDecoder(object sender, RoutedEventArgs args)
        {
            if (View.IsVisible && Files.SelectedItem is Asset a)
                OpenPreview(a, Seek.Value, !player.IsPlaying);
        }
        player.EncounteredError += (_, _) => Dispatcher.InvokeAsync(() =>
        {
            if (lifetime.IsCancellationRequested || Cover.Visibility == Visibility.Visible || player.State != VLCState.Error || Files.SelectedItem is not Asset a) return;
            if (!softwareRetry && ForceSoftware.IsChecked != true)
            {
                Status.Text = "预览失败，正在尝试软件解码";
                OpenPreview(a, Seek.Value, true, true);
            }
            else Status.Text = "无法预览此素材，请检查文件是否可用";
        });
        Seek.ValueChanged += (_, _) =>
        {
            if (updating || (Cover.Visibility != Visibility.Visible && player.State != VLCState.Ended && !player.IsSeekable)) return;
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
        pendingPausedSeek = null;
        if ((Cover.Visibility == Visibility.Visible || player.State == VLCState.Ended) && Files.SelectedItem is Asset a)
            OpenPreview(a, Math.Min(Seek.Value, Math.Max(0, Seek.Maximum - .1)), true);
        else if (player.IsSeekable) player.Time = (long)(Seek.Value * 1000);
    }

    // Keep letterboxing in WPF so resizing the native video surface cannot leave stale margins.
    void ResizePreview(object sender, SizeChangedEventArgs e)
    {
        FitPreview();
        QueuePreviewClip();
    }

    [DllImport("gdi32.dll")]
    static extern nint CreateRoundRectRgn(int left, int top, int right, int bottom, int width, int height);
    [DllImport("user32.dll")]
    static extern int SetWindowRgn(nint window, nint region, bool redraw);
    [DllImport("gdi32.dll")]
    static extern bool DeleteObject(nint obj);

    bool clipPending;
    void QueuePreviewClip()
    {
        if (clipPending) return;
        clipPending = true;
        Dispatcher.InvokeAsync(() =>
        {
            clipPending = false;
            if (!View.IsVisible || lifetime.IsCancellationRequested) return;
            // VLC draws in a child HWND outside WPF's clip. Map the entire frame
            // into its coordinates so letterboxing never rounds the picture itself.
            var hwnd = player.Hwnd;
            if (hwnd == 0 || !GetWindowRect(hwnd, out var rect)) return;
            var origin = PreviewSurface.PointToScreen(new Point());
            var end = PreviewSurface.PointToScreen(new Point(PreviewSurface.ActualWidth, PreviewSurface.ActualHeight));
            int radius = (int)Math.Round(PreviewFrame.CornerRadius.TopLeft * VisualTreeHelper.GetDpi(View).DpiScaleX);
            int left = (int)Math.Round(origin.X) - rect.Left;
            int top = (int)Math.Round(origin.Y) - rect.Top;
            int right = (int)Math.Round(end.X) - rect.Left;
            if (top <= -radius || (left <= -radius && right >= rect.Right - rect.Left + radius))
            {
                SetWindowRgn(hwnd, 0, true);
                return;
            }
            // Extend below the video to keep the bottom corners square.
            var region = CreateRoundRectRgn(left, top, right + 1, rect.Bottom - rect.Top + radius + 1, radius * 2, radius * 2);
            if (region != 0 && SetWindowRgn(hwnd, region, true) == 0) DeleteObject(region);
        }, DispatcherPriority.Loaded);
    }

    void FitPreview()
    {
        double w = PreviewSurface.ActualWidth, h = PreviewSurface.ActualHeight;
        if (w <= 0 || h <= 0 || Files.SelectedItem is not Asset a) return;
        double ratio = a.Source.Video.DisplayAspect;
        if (ratio <= 0) ratio = w / h;
        View.Width = Math.Min(w, h * ratio);
        View.Height = Math.Min(h, w / ratio);
    }

    void OpenPreview(Asset a, double start, bool paused, bool forceSoftware = false, string? subtitles = null)
    {
        EndCrop();
        seekDelay.Stop();
        player.Stop();
        // VLC creates a separate output window if playback starts without the WPF host.
        ShowIt(View, true);
        UpdateLayout();
        FitPreview();
        UpdateLayout();
        if (!View.IsVisible || player.Hwnd == 0)
        {
            ShowIt(View, false);
            Status.Text = "预览窗口尚未就绪，请重新播放";
            return;
        }
        ClearCover();
        softwareRetry = forceSoftware;
        decoder = "";
        bool hw = ForceSoftware.IsChecked != true && !forceSoftware;
        player.EnableHardwareDecoding = hw;
        using var media = new Media(vlc, new Uri(a.Path));
        media.AddOption(hw ? ":avcodec-hw=any" : ":avcodec-hw=none");
        if (paused) media.AddOption(":start-paused");
        pendingPausedSeek = paused && start > 0 ? (long)(start * 1000) : null;
        if (!paused && start > 0) media.AddOption(FormattableString.Invariant($":start-time={start:F3}"));
        if (subtitles != null) media.AddOption(":sub-file=" + subtitles);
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
        bool compact = e.NewSize.Width < 540;
        Grid.SetRow(AudioControls, compact ? 1 : 0);
        Grid.SetColumn(AudioControls, compact ? 0 : 3);
        Grid.SetColumnSpan(AudioControls, compact ? 4 : 1);
        AudioControls.Margin = compact ? new Thickness(0, 4, 0, 0) : default;
    }
}

/// <summary>Use a single continuous stroke over the fill, including on fractional DPI.</summary>
public sealed class PreviewBorder : Border
{
    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        double stroke = Math.Round(BorderThickness.Top * scale) / scale;
        double radius = CornerRadius.TopLeft;
        // The controls below own the lower corners. Clip off the lower arc.
        dc.PushClip(new RectangleGeometry(new Rect(RenderSize)));
        dc.DrawRoundedRectangle(Background, new Pen(BorderBrush, stroke),
            new Rect(stroke / 2, stroke / 2, Math.Max(0, ActualWidth - stroke), ActualHeight + radius),
            radius, radius);
        dc.Pop();
    }
}
