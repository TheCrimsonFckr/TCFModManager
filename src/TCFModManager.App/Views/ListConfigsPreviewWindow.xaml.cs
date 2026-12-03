using System.Windows;
using TCFModManager.App.Behaviors;
using TCFModManager.App.Localization;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using Wpf.Ui.Controls;

namespace TCFModManager.App.Views;

public sealed record ListConfigsPreviewValue(string Text, bool LooksPrivate);

public sealed record ListConfigsPreviewFile(string Title, string Badge, bool WholeLooksPrivate, IReadOnlyList<ListConfigsPreviewValue> Values);

public sealed record ListConfigsPreviewMod(string Name, IReadOnlyList<ListConfigsPreviewFile> Files);

public partial class ListConfigsPreviewWindow : FluentWindow
{
    private ListConfigsPreviewWindow(string listName, IReadOnlyList<(string Name, IReadOnlyList<ListConfigFile> Configs)> carried)
    {
        InitializeComponent();
        WindowScaling.Attach(this);
        DialogFit.Attach(this);

        LeadText.Text = LocalizationService.Text(Strings.ConfigsPreview_LeadFormat, listName);
        ModsList.ItemsSource = carried.Select(c => new ListConfigsPreviewMod(c.Name, c.Configs.Select(File).ToList())).ToList();

        Owner = Application.Current?.MainWindow;
        WindowStartupLocation = Owner is not null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
    }

    public static bool Confirm(string listName, IReadOnlyList<(string Name, IReadOnlyList<ListConfigFile> Configs)> carried) =>
        carried.Count == 0 || new ListConfigsPreviewWindow(listName, carried).ShowDialog() == true;

    private static ListConfigsPreviewFile File(ListConfigFile file)
    {
        var whole = file.Offer == ListConfigOffer.Whole;

        return new ListConfigsPreviewFile(
            IncludeConfigsWindow.TitleOf(file),
            whole ? Strings.IncludeConfigs_WholeFile : Strings.ConfigsPreview_ChangesOnly,
            whole && ListConfigCapture.ContentLooksSecret(file.Content ?? string.Empty),
            (file.Values ?? [])
                .Select(v => new ListConfigsPreviewValue(
                    LocalizationService.Text(Strings.IncludeConfigs_ValueFormat, v.Key, v.Value),
                    ListConfigCapture.LooksSecret(v.Key, v.Value)))
                .ToList());
    }

    private void ContinueButton_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void CancelButton_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
