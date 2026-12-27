using System.Windows;
using TCFModManager.App.Behaviors;
using Wpf.Ui.Controls;

namespace TCFModManager.App.Views;

// OPEN-103 S11: said while the app finishes the change under way before it closes - see InstallExit.
public partial class FinishingWindow : FluentWindow
{
    private bool _done;

    private FinishingWindow(string waiting, bool keepsDownloads)
    {
        InitializeComponent();
        WindowScaling.Attach(this);
        DialogFit.Attach(this);

        WaitingText.Text = waiting;
        QueueText.Visibility = keepsDownloads ? Visibility.Visible : Visibility.Collapsed;

        Owner = Application.Current?.MainWindow is { IsVisible: true } owner ? owner : null;
        WindowStartupLocation = Owner is not null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;

        if (Owner is null)
        {
            Topmost = true;
            ShowInTaskbar = true;
        }

        Closing += (_, e) => e.Cancel = !_done && !AppTray.IsQuitting;
    }

    public static FinishingWindow Open(string waiting, bool keepsDownloads)
    {
        var window = new FinishingWindow(waiting, keepsDownloads);
        window.Show();
        return window;
    }

    public void Done()
    {
        _done = true;
        Close();
    }
}
