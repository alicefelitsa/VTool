using System.Windows;

namespace Studio;

public partial class ClearQueueDialog : Window
{
    public ClearQueueDialog(int count)
    {
        InitializeComponent();
        Heading.Text = $"清空全部 {count} 项任务？";
        Loaded += (_, _) => CancelButton.Focus();
    }

    void Confirm(object sender, RoutedEventArgs e) => DialogResult = true;
}
