using System.Windows;

namespace Studio;

public partial class PromptDialog : Window
{
    public PromptDialog(string title, string message, string? action = null, string icon = "\uE946", bool destructive = true)
    {
        InitializeComponent();
        Title = Heading.Text = title;
        Details.Text = message;
        Glyph.Text = icon;
        if (action == null)
        {
            CancelButton.Visibility = Visibility.Collapsed;
            ConfirmButton.IsDefault = ConfirmButton.IsCancel = true;
        }
        else if (destructive)
        {
            Badge.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "RedSoft");
            Glyph.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "RedInk");
            ConfirmButton.ClearValue(System.Windows.Controls.Control.BackgroundProperty);
            ConfirmButton.ClearValue(System.Windows.Controls.Control.ForegroundProperty);
            ConfirmButton.Style = (Style)FindResource("RemoveAction");
            ConfirmButton.Content = action;
            ConfirmButton.Tag = icon;
        }
        else ConfirmButton.Content = action;
        Loaded += (_, _) => (action == null ? ConfirmButton : CancelButton).Focus();
    }

    internal sealed record ParameterSource(string Name, string Path, bool AllChecked)
    {
        public string Lead => AllChecked ? "所有视频使用" : "已勾选的视频使用";
        public override string ToString() => $"{Lead} {Name} 的参数来设置。";
    }

    internal void ShowHeightNotice(int height, int smaller)
    {
        if (smaller == 0) return;
        HeightNotice.Text = $"共用 {height}p 时，{smaller} 个较小的视频保留原尺寸。";
        HeightNotice.Visibility = Visibility.Visible;
    }

    internal static PromptDialog ApplySettings(string source, string path, bool allChecked)
    {
        var dialog = new PromptDialog("应用当前视频参数？",
            "将覆盖下列视频在本页的设置。已加入队列的任务不受影响。",
            "确认应用", "\uE8FD", false) { Width = 414 };
        dialog.ApplyScope.Visibility = Visibility.Visible;
        dialog.ApplyScope.Content = new ParameterSource(source, path, allChecked);
        return dialog;
    }

    internal static PromptDialog Batch(int count, string source, string path, bool allChecked, bool start)
    {
        var dialog = new PromptDialog("请选择批量处理方式", $"已勾选 {count} 个视频，处理参数不一致。",
            start ? "开始处理" : "加入队列", "\uE8FD", false) { Width = 414 };
        dialog.BatchOptions.Visibility = Visibility.Visible;
        var parameters = new ParameterSource(source, path, allChecked);
        dialog.UseShared.Content = parameters;
        System.Windows.Automation.AutomationProperties.SetName(dialog.UseShared, parameters.ToString());
        dialog.ConfirmButton.IsDefault = true;
        dialog.Loaded += (_, _) => dialog.UseIndividual.Focus();
        return dialog;
    }

    internal static PromptDialog ClearTasks(int count) => new($"清空全部 {count} 项任务？",
        "仅移除任务记录，原视频和已导出的文件都会保留。", "清空队列", "\uE74D");

    internal static bool AskToExit(Window owner) => new PromptDialog("停止当前任务并退出？",
        "当前任务会停止，队列会保留。下次点击「开始全部」时，未完成的任务将从头处理。", "停止并退出", "\uE71A") { Owner = owner }.ShowDialog() == true;

    internal static void Notice(Window? owner, string title, string message)
    {
        var dialog = new PromptDialog(title, message);
        if (owner is { IsVisible: true }) dialog.Owner = owner;
        else { dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen; dialog.ShowInTaskbar = true; }
        dialog.ShowDialog();
    }

    void Confirm(object sender, RoutedEventArgs e) => DialogResult = true;
}
