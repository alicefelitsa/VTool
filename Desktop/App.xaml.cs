using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Studio;

public partial class App : Application
{
    Mutex? single = null;
    EventWaitHandle? activate = null, restart = null;
    internal bool RestartRequested() => restart?.WaitOne(0) == true;
    internal bool ActivateRequested() => activate?.WaitOne(0) == true;
    internal static bool NavigationKey(Key key) => key is Key.Tab or Key.Left or Key.Right or Key.Up or Key.Down
        or Key.Home or Key.End or Key.PageUp or Key.PageDown;

    void ShowKeyboardRing(bool visible)
    {
        var brush = visible ? SystemColors.HighlightBrush : Brushes.Transparent;
        if (!ReferenceEquals(Resources["KeyboardRing"], brush)) Resources["KeyboardRing"] = brush;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args is ["--install-update", var pid, var digest] && int.TryParse(pid, out int parentId))
        {
            Shutdown(PortableUpdate.Run(parentId, digest));
            return;
        }
        // Alt reveals WPF's default focus cues. Keep shortcuts working and show a ring only for navigation.
        ShowKeyboardRing(SystemParameters.HighContrast);
        EventManager.RegisterClassHandler(typeof(Window), Keyboard.PreviewKeyDownEvent, new KeyEventHandler((_, e) =>
        {
            if (NavigationKey(e.Key)) ShowKeyboardRing(true);
            else if ((e.Key == Key.System ? e.SystemKey : e.Key) is Key.LeftAlt or Key.RightAlt)
                ShowKeyboardRing(SystemParameters.HighContrast);
        }), true);
        EventManager.RegisterClassHandler(typeof(Window), Mouse.PreviewMouseDownEvent,
            new MouseButtonEventHandler((_, _) => ShowKeyboardRing(SystemParameters.HighContrast)), true);
        PortableUpdate.ReadRestartInfo();
        StartupUri = new Uri("MainWindow.xaml", UriKind.Relative);
#if !DESKTOP_SMOKE
        single = new Mutex(true, @"Local\VTool.Desktop", out bool owner);
        activate = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\VTool.Activate");
        if (!owner)
        {
            activate.Set();
            single.Dispose(); single = null;
            Shutdown();
            return;
        }
        restart = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\VTool.Restart");
#endif
        base.OnStartup(e);
    }
    protected override void OnExit(ExitEventArgs e)
    {
        restart?.Dispose(); activate?.Dispose();
        single?.ReleaseMutex(); single?.Dispose();
        base.OnExit(e);
    }
}
