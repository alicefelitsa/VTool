using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Shell;
namespace Studio;

public partial class MainWindow
{
    [StructLayout(LayoutKind.Sequential)]
    struct Bounds { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo { public int Size; public Bounds Screen, Work; public uint Flags; }

    [DllImport("user32.dll")]
    static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr window, out Bounds rect);

    // A maximized Windows frame extends past the working area by the resize border.
    void FitChrome()
    {
        if (PresentationSource.FromVisual(this) is not HwndSource source) return;
        var inset = new Thickness();
        if (WindowState == WindowState.Maximized)
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetWindowRect(source.Handle, out var rect) && GetMonitorInfo(MonitorFromWindow(source.Handle, 2), ref info))
            {
                var scale = source.CompositionTarget.TransformFromDevice;
                inset = new Thickness(Math.Max(0, info.Work.Left - rect.Left) * scale.M11,
                    Math.Max(0, info.Work.Top - rect.Top) * scale.M22,
                    Math.Max(0, rect.Right - info.Work.Right) * scale.M11,
                    Math.Max(0, rect.Bottom - info.Work.Bottom) * scale.M22);
            }
        }
        Shell.Margin = inset;
        var chrome = WindowChrome.GetWindowChrome(this);
        // With zero glass, WindowChrome shapes the native window region on Windows 10 and 11.
        bool maximized = WindowState == WindowState.Maximized;
        WindowOutline.Visibility = maximized ? Visibility.Collapsed : Visibility.Visible;
        // The uniform non-glass WindowChrome region passes this value to GDI as
        // the ellipse diameter. The WPF border uses a radius in the same units.
        chrome.CornerRadius = new CornerRadius(maximized ? 0 : 2 * WindowOutline.CornerRadius.TopLeft);
        if (TitleBar.ActualHeight > 6) chrome.CaptionHeight = TitleBar.ActualHeight + inset.Top - chrome.ResizeBorderThickness.Top;
    }

    record WindowSize(double Width, double Height, bool Maximized);
    bool lastMaximized;
    void ConfigureWindow()
    {
        Title = VersionLabel.Text = $"VTool {ReleaseUpdate.Current}";
        var area = SystemParameters.WorkArea;
        MinWidth = Math.Min(MinWidth, area.Width);
        MinHeight = Math.Min(MinHeight, area.Height);
        var saved = store.Load<WindowSize>("window");
        Width = Math.Clamp(saved?.Width ?? Width, MinWidth, area.Width);
        Height = Math.Clamp(saved?.Height ?? Height, MinHeight, area.Height);
        StateChanged += (_, _) =>
        {
            if (WindowState != WindowState.Minimized)
                lastMaximized = WindowState == WindowState.Maximized;
            MaximizeButton.Content = lastMaximized ? "\uE923" : "\uE922";
            MaximizeButton.ToolTip = lastMaximized ? "还原" : "最大化";
            FitChrome();
        };
        Loaded += (_, _) => FitChrome();
        SizeChanged += (_, _) => FitChrome();
        DpiChanged += (_, _) => Dispatcher.InvokeAsync(FitChrome);
        lastMaximized = saved?.Maximized == true;
        if (lastMaximized) WindowState = WindowState.Maximized;
    }
    void RememberWindow()
    {
        var rect = RestoreBounds;
        if (!rect.IsEmpty && rect.Width > 0 && rect.Height > 0)
            store.Save("window", new WindowSize(rect.Width, rect.Height, lastMaximized));
    }
}
