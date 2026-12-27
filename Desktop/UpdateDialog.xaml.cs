using System.IO;
using System.Net.Http;
using System.Windows;
using Serilog;

namespace Studio;

public partial class MainWindow
{
    int importsActive;
    bool updateOpen;
    bool manualCheckStarted;
    ReleaseUpdate? pendingUpdate;
    bool UpdateBusy => running || importsActive > 0 || !Device.IsEnabled;

    async Task CheckStartupUpdate(Func<CancellationToken, Task<ReleaseUpdate?>> check)
    {
        if (manualCheckStarted) return;
        try
        {
            var latest = await check(lifetime.Token);
            if (!manualCheckStarted && !lifetime.IsCancellationRequested &&
                latest is { Valid: true } && latest.Version > ReleaseUpdate.Current)
                pendingUpdate = latest;
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex) { Log.Warning(ex, "启动时检查更新失败"); }
    }

    void TryShowStartupUpdate()
    {
        if (pendingUpdate is not { } latest || updateOpen || UpdateBusy) return;
        pendingUpdate = null;
        ShowUpdateDialog(latest);
    }

    void CheckUpdates(object sender, RoutedEventArgs e)
    {
        if (updateOpen) return;
        if (UpdateBusy)
        {
            PromptDialog.Notice(this, "暂时无法检查更新", "请等待当前处理、导入或设备检测完成后再检查更新。");
            return;
        }
        manualCheckStarted = true;
        pendingUpdate = null;
        ShowUpdateDialog(null);
    }

    void ShowUpdateDialog(ReleaseUpdate? latest)
    {
        updateOpen = true;
        bool restart;
        try
        {
            restart = new UpdateDialog(latest) { Owner = this }.ShowDialog() == true;
        }
        finally { updateOpen = false; }
        if (!restart) return;
        store.Save("reopen", assets.Select(a => a.Path).ToArray());
        Close();
    }
}

public partial class UpdateDialog : Window
{
    ReleaseUpdate? offer;
    CancellationTokenSource? active;
    bool installing;

    public UpdateDialog() : this(null) { }

    internal UpdateDialog(ReleaseUpdate? latest)
    {
        InitializeComponent();
        if (latest == null) Loaded += CheckLatest;
        else Loaded += (_, _) => ShowOffer(latest);
        Closing += (_, e) =>
        {
            if (active == null) return;
            e.Cancel = true;
            if (!installing) active.Cancel();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape) Close();
        };
    }

    void ShowInfo(string title, string message, ReleaseUpdate? update = null)
    {
        Heading.Text = title;
        Details.Text = message;
        Bar.Visibility = Visibility.Collapsed;
        offer = update;
        Back.Visibility = offer == null ? Visibility.Collapsed : Visibility.Visible;
        ActionButton.IsEnabled = true;
        ActionButton.Content = offer == null ? "确定" : "更新并重启";
        if (offer == null) ActionButton.Focus(); else Back.Focus();
    }

    async void CheckLatest(object sender, RoutedEventArgs e)
    {
        using var check = new CancellationTokenSource();
        active = check;
        try
        {
            var latest = await ReleaseUpdate.LatestAsync(check.Token);
            var current = $"当前版本 VTool {ReleaseUpdate.Current}";
            if (latest == null) ShowInfo("暂无正式版本", current + "。GitHub 暂未提供可用的正式版。");
            else if (latest.Version <= ReleaseUpdate.Current) ShowInfo("已是最新版本", current);
            else if (!latest.Valid)
                ShowInfo("更新包尚未就绪", $"已发现 {latest.Version}，但缺少可验证的 Windows 安装包。请稍后重试。");
            else ShowOffer(latest);
        }
        catch (Exception ex) { if (!check.IsCancellationRequested) Failure(ex); }
        finally { active = null; }
        if (check.IsCancellationRequested) Close();
    }

    void ShowOffer(ReleaseUpdate latest) => ShowInfo($"发现新版本 {latest.Version}",
        $"当前版本 VTool {ReleaseUpdate.Current}，{latest.Package}下载量 {latest.DisplaySize}。\n安装后将自动重启，任务队列和素材列表会恢复。未加入队列的临时编辑可能丢失。", latest);

    void Failure(Exception ex)
    {
        Log.Warning(ex, "检查或下载更新失败");
        ShowInfo("更新未完成", ex switch
        {
            OperationCanceledException => "连接超时，请稍后重试。",
            HttpRequestException => "无法访问 GitHub，请检查网络或稍后重试。",
            UnauthorizedAccessException => "目录不可写，请将 VTool 移到有写入权限的目录。",
            InvalidDataException => ex.Message,
            IOException => "请检查磁盘空间及文件占用情况。当前版本未更改。",
            _ => "无法读取更新信息，当前版本未更改。"
        });
    }

    void Dismiss(object sender, RoutedEventArgs e) => Close();

    async void Accept(object sender, RoutedEventArgs e)
    {
        if (active != null || offer == null) { Close(); return; }
        using var cts = new CancellationTokenSource();
        active = cts;
        var release = offer;
        Back.Visibility = Visibility.Collapsed;
        ActionButton.Content = "取消下载";
        Heading.Text = $"正在下载 VTool {release.Version}";
        Details.Text = "正在连接 GitHub…";
        Bar.Visibility = Visibility.Visible;
        Bar.IsIndeterminate = false;
        string? work = null;
        bool started = false;
        try
        {
            work = PortableUpdate.CreateWorkspace();
            var progress = new Progress<int>(value =>
            {
                if (active != cts || installing) return;
                Bar.Value = value;
                Details.Text = $"{release.Package} {release.DisplaySize}   ·   {value}%";
            });
            await Task.Run(() => release.DownloadAsync(work, progress, cts.Token));
            cts.Token.ThrowIfCancellationRequested();
            installing = true;
            ActionButton.IsEnabled = false;
            Heading.Text = "正在准备更新";
            Details.Text = "正在校验并解压，完成后将自动重启。";
            Bar.IsIndeterminate = true;
            bool dark = Owner is MainWindow { DarkTheme: true };
            await Task.Run(() => PortableUpdate.StartAsync(work, release.Digest!, cts.Token, dark));
            started = true;
        }
        catch (Exception ex) when (release.Full is { } full && !cts.IsCancellationRequested)
        {
            Log.Warning(ex, "增量更新未完成");
            ShowInfo("增量更新未完成", $"当前版本未更改。可改用完整包下载 {full.DisplaySize}，也可以稍后重试。", full);
            ActionButton.Content = "下载完整包并重启";
        }
        catch (Exception ex) { if (!cts.IsCancellationRequested) Failure(ex); }
        finally
        {
            active = null;
            installing = false;
            if (!started && work != null) PortableUpdate.Cleanup(work);
        }
        if (started) DialogResult = true;
        else if (cts.IsCancellationRequested) Close();
    }
}
