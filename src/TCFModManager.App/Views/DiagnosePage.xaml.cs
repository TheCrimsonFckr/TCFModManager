using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TCFModManager.App.Behaviors;
using TCFModManager.App.ViewModels;
using TCFModManager.Core.Services;

namespace TCFModManager.App.Views;

// Diagnose logs (OPEN-12 F8). Reads the logs each time it is shown - they change with every run.
public partial class DiagnosePage : Page
{
    public DiagnoseViewModel ViewModel { get; }

    public DiagnosePage()
    {
        ViewModel = new DiagnoseViewModel();
        DataContext = ViewModel;
        InitializeComponent();

        // The wheel scrolls the findings from anywhere on the page - see DependenciesPage.
        AddHandler(PreviewMouseWheelEvent, new MouseWheelEventHandler(Page_PreviewMouseWheel), true);
        AppServices.BrokenModFinder.Ended += async (_, _) => await ViewModel.RefreshCommand.ExecuteAsync(null);
    }

    private readonly Services.SeenInstall _seen = new();

    // Read again on an open only when the install or one of the logs has changed since the last open.
    private async void DiagnosePage_Loaded(object sender, RoutedEventArgs e)
    {
        if (await _seen.ChangedAsync(LogStamps)) await ViewModel.RefreshCommand.ExecuteAsync(null);
    }

    private static string LogStamps(string? installPath)
    {
        var files = LogFiles.Find(installPath);
        return string.Join("|", new[] { files.Server, files.BepInEx, files.GameErrors, files.Launcher }
            .Select(f => f is not null && new FileInfo(f) is { Exists: true } info ? $"{f}:{info.Length}:{info.LastWriteTimeUtc.Ticks}" : "-"));
    }

    private void Page_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (UiScaleKeys.ControlHeld) return;

        FindingsScrollViewer.ScrollToVerticalOffset(FindingsScrollViewer.VerticalOffset - e.Delta);
        e.Handled = true;
    }
}
