using System.Windows;

namespace Studio;

public partial class App : Application
{
    Mutex? single = null;
    EventWaitHandle? activate = null, restart = null;
    internal bool RestartRequested() => restart?.WaitOne(0) == true;
    internal bool ActivateRequested() => activate?.WaitOne(0) == true;
    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args is ["--install-update", var pid, var digest] && int.TryParse(pid, out int parentId))
        {
            Shutdown(PortableUpdate.Run(parentId, digest));
            return;
        }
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
