using System.Windows;
using TCFModManager.App.Behaviors;
using TCFModManager.App.Localization;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using Wpf.Ui.Controls;

namespace TCFModManager.App.Views;

public sealed class IncludeConfigsFileRow
{
    public required CapturedConfigFile Captured { get; init; }

    public required string Title { get; init; }

    public bool IsIncluded { get; set; }

    public bool WholeLooksPrivate => Captured.ContentLooksSecret;
}

public partial class IncludeConfigsWindow : FluentWindow
{
    private readonly IReadOnlyList<ListConfigFile>? _current;
    private readonly List<IncludeConfigsFileRow> _files;
    private List<ListConfigFile>? _result;

    private IncludeConfigsWindow(string modName, IReadOnlyList<ListConfigFile>? current, ListConfigCaptureResult captured)
    {
        _current = current is { Count: > 0 } ? current : null;

        InitializeComponent();
        WindowScaling.Attach(this);
        DialogFit.Attach(this);

        WindowTitleBar.Title = Title = LocalizationService.Text(Strings.IncludeConfigs_TitleFormat, modName);

        _files = captured.Files.Select(FileRow).ToList();
        FilesList.ItemsSource = _files;
        NotesList.ItemsSource = captured.Notes.Select(Note).ToList();
        NothingText.Visibility = _files.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (captured is { Files.Count: 0, Notes.Count: 0 }) ShowNoConfigFile(modName);

        Owner = Application.Current?.MainWindow;
        WindowStartupLocation = Owner is not null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
    }

    public static List<ListConfigFile>? Choose(string modName, IReadOnlyList<ListConfigFile>? current, ListConfigCaptureResult captured)
    {
        var window = new IncludeConfigsWindow(modName, current, captured);
        return window.ShowDialog() == true ? window._result : null;
    }

    private void ShowNoConfigFile(string modName)
    {
        LeadText.Visibility = Visibility.Collapsed;
        SaveButton.Visibility = Visibility.Collapsed;
        SendNoneButton.Visibility = _current is null ? Visibility.Collapsed : Visibility.Visible;
        CancelButton.Content = Strings.Common_Close;
        CancelButton.IsDefault = true;
        NothingText.Text = LocalizationService.Text(Strings.IncludeConfigs_NoConfigFileFormat, modName);
        NothingText.Visibility = Visibility.Visible;
    }

    private IncludeConfigsFileRow FileRow(CapturedConfigFile captured)
    {
        var file = captured.File;
        var included = _current is null
            ? !captured.ContentLooksSecret
            : _current.Any(c =>
                c.Root == file.Root
                && string.Equals(c.Folder, file.Folder, StringComparison.OrdinalIgnoreCase)
                && string.Equals(c.Path, file.Path, StringComparison.OrdinalIgnoreCase));

        return new IncludeConfigsFileRow { Captured = captured, Title = TitleOf(file), IsIncluded = included };
    }

    public static string TitleOf(ListConfigFile file) => file.Root switch
    {
        ListConfigRoot.BepInExConfig => $"BepInEx/config/{file.Path}",
        ListConfigRoot.Plugin => $"BepInEx/plugins/{file.Folder}/{file.Path}",
        _ => $"{file.Folder}/{file.Path}",
    };

    private static string Note(ListConfigCaptureNote note) => LocalizationService.Text(
        note.Kind switch
        {
            ListConfigCaptureNoteKind.TooLarge => Strings.IncludeConfigs_NoteTooLargeFormat,
            ListConfigCaptureNoteKind.NotAllowed => Strings.IncludeConfigs_NoteNotAllowedFormat,
            _ => Strings.IncludeConfigs_NoteUnreadableFormat,
        },
        note.Path);

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        _result = _files.Where(f => f.IsIncluded).Select(f => f.Captured.File).ToList();
        DialogResult = true;
    }

    private void SendNoneButton_Click(object sender, RoutedEventArgs e)
    {
        _result = [];
        DialogResult = true;
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
