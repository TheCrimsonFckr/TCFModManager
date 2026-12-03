using System.Windows;
using TCFModManager.App.Behaviors;
using TCFModManager.App.Localization;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using Wpf.Ui.Controls;

namespace TCFModManager.App.Views;

public sealed class IncludeConfigsValueRow
{
    public required ListConfigValue Value { get; init; }

    public required string Text { get; init; }

    public bool IsPersonal { get; init; }

    public bool LooksPrivate { get; init; }

    public bool IsTicked { get; set; }
}

public sealed class IncludeConfigsFileRow
{
    public required CapturedConfigFile Captured { get; init; }

    public required string Title { get; init; }

    public bool IsWhole => Captured.File.Offer == ListConfigOffer.Whole;

    public bool IsIncluded { get; set; }

    public bool WholeLooksPrivate => IsWhole && Captured.ContentLooksSecret;

    public List<IncludeConfigsValueRow> Values { get; init; } = [];

    public ListConfigFile? Result() =>
        IsWhole
            ? IsIncluded ? Captured.File : null
            : Captured.Keep(Values.Where(v => v.IsTicked).Select(v => v.Value));
}

public partial class IncludeConfigsWindow : FluentWindow
{
    private readonly Func<ListConfigOffer, ListConfigCaptureResult> _capture;
    private IReadOnlyList<ListConfigFile>? _current;
    private List<IncludeConfigsFileRow> _files = [];
    private List<ListConfigFile>? _result;
    private bool _loading = true;

    private IncludeConfigsWindow(string modName, IReadOnlyList<ListConfigFile>? current, Func<ListConfigOffer, ListConfigCaptureResult> capture)
    {
        _capture = capture;
        _current = current is { Count: > 0 } ? current : null;

        InitializeComponent();
        WindowScaling.Attach(this);
        DialogFit.Attach(this);

        WindowTitleBar.Title = Title = LocalizationService.Text(Strings.IncludeConfigs_TitleFormat, modName);

        var offer = ListConfigCapture.OfferOf(_current);
        (offer == ListConfigOffer.Whole ? WholeRadio : ChangedRadio).IsChecked = true;
        Load(offer);
        _loading = false;

        Owner = Application.Current?.MainWindow;
        WindowStartupLocation = Owner is not null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
    }

    public static List<ListConfigFile>? Choose(
        string modName,
        IReadOnlyList<ListConfigFile>? current,
        Func<ListConfigOffer, ListConfigCaptureResult> capture)
    {
        var window = new IncludeConfigsWindow(modName, current, capture);
        return window.ShowDialog() == true ? window._result : null;
    }

    private void Load(ListConfigOffer offer)
    {
        var captured = _capture(offer);

        _files = captured.Files.Select(FileRow).ToList();
        FilesList.ItemsSource = _files;
        NotesList.ItemsSource = captured.Notes.Select(Note).ToList();
        NothingText.Visibility = _files.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private IncludeConfigsFileRow FileRow(CapturedConfigFile captured)
    {
        var file = captured.File;
        var existing = _current?.FirstOrDefault(c =>
            c.Root == file.Root
            && string.Equals(c.Folder, file.Folder, StringComparison.OrdinalIgnoreCase)
            && string.Equals(c.Path, file.Path, StringComparison.OrdinalIgnoreCase));

        var keys = new HashSet<string>((existing?.Values ?? []).Select(ListConfigListState.ValueKey), StringComparer.Ordinal);

        return new IncludeConfigsFileRow
        {
            Captured = captured,
            Title = TitleOf(file),
            IsIncluded = _current is null ? !captured.ContentLooksSecret : existing is not null,
            Values = captured.Values.Select(v => new IncludeConfigsValueRow
            {
                Value = v.Value,
                Text = LocalizationService.Text(Strings.IncludeConfigs_ValueFormat, v.Value.Key, v.Value.Value),
                IsPersonal = v.IsPersonal,
                LooksPrivate = v.LooksSecret,
                IsTicked = _current is null ? !v.IsPersonal && !v.LooksSecret : keys.Contains(ListConfigListState.ValueKey(v.Value)),
            }).ToList(),
        };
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
            ListConfigCaptureNoteKind.SentWhole => Strings.IncludeConfigs_NoteSentWholeFormat,
            ListConfigCaptureNoteKind.NothingChanged => Strings.IncludeConfigs_NoteNothingChangedFormat,
            ListConfigCaptureNoteKind.TooLarge => Strings.IncludeConfigs_NoteTooLargeFormat,
            ListConfigCaptureNoteKind.NotAllowed => Strings.IncludeConfigs_NoteNotAllowedFormat,
            _ => Strings.IncludeConfigs_NoteUnreadableFormat,
        },
        note.Path);

    private void Offer_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;

        _current = null;
        Load(WholeRadio.IsChecked == true ? ListConfigOffer.Whole : ListConfigOffer.Changed);
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        _result = _files.Select(f => f.Result()).OfType<ListConfigFile>().ToList();
        DialogResult = true;
    }

    private void SendNoneButton_Click(object sender, RoutedEventArgs e)
    {
        _result = [];
        DialogResult = true;
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
