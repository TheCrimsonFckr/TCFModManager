using CommunityToolkit.Mvvm.Input;
using TCFModManager.App.Localization;
using TCFModManager.App.Services;
using TCFModManager.App.Views;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;

namespace TCFModManager.App.ViewModels;

public partial class ModListsViewModel
{
    private static readonly ConfigBaselineStore ConfigBaselines = new();

    private static readonly ModConfigOptionsStore ConfigOptions = new();

    public bool SelectionHasConfigs => Entries.Any(e => e.HasConfigs);

    public bool OffersConfigs
    {
        get => Selected?.List.ConfigsOff != true;
        set
        {
            if (Selected is not { IsEditable: true } row || value == OffersConfigs) return;

            row.List.ConfigsOff = !value;
            AppServices.ModLists.SetConfigsOff(row.Id, !value);
            OnPropertyChanged();
            StatusMessage = value ? Strings.ModLists_ConfigsOfferedOn : Strings.ModLists_ConfigsOfferedOff;
        }
    }

    private bool CanRefreshConfigs() => SelectionIsEditable && SelectionHasConfigs;

    [RelayCommand(CanExecute = nameof(SelectionIsEditable))]
    private async Task IncludeConfigsAsync(ModListEntryRowViewModel? entry)
    {
        if (entry is null || Selected is null) return;

        var installPath = AppServices.SptEnvironment.InstallPath;
        if (string.IsNullOrWhiteSpace(installPath))
        {
            StatusMessage = AppMessages.NoSptInstallFolder;
            return;
        }

        var options = ConfigOptions.Effective();
        var (mods, discovered) = await Task.Run(() =>
        {
            var installed = InstalledScan.Run(installPath);
            return (ModsFor(entry.Entry, installed), ModConfigDiscovery.Find(installPath, installed, options));
        });

        if (mods.Count == 0)
        {
            StatusMessage = Text(Strings.ModLists_ConfigsModNotInstalledFormat, entry.Name);
            return;
        }

        var chosen = IncludeConfigsWindow.Choose(
            entry.Name,
            entry.Entry.Configs,
            offer => ListConfigCapture.Capture(installPath, entry.Entry, mods, discovered, offer, ConfigBaselines, options));

        if (chosen is null) return;

        var index = Entries.IndexOf(entry);
        if (index < 0) return;

        var updated = entry.Entry.WithConfigs(chosen);
        var after = Entries.Select((e, i) => i == index ? updated : e.Entry).ToList();

        if (!ListConfigCapture.FitsList(after))
        {
            StatusMessage = TooLarge(after);
            return;
        }

        Entries[index] = Row(updated);
        UnsavedCount++;
        Notify();

        StatusMessage = Text(
            updated.Configs is null ? Strings.ModLists_ConfigsRemovedFormat : Strings.ModLists_ConfigsIncludedFormat,
            entry.Name);
    }

    [RelayCommand(CanExecute = nameof(CanRefreshConfigs))]
    private async Task RefreshConfigsAsync()
    {
        if (Selected is null) return;

        var installPath = AppServices.SptEnvironment.InstallPath;
        if (string.IsNullOrWhiteSpace(installPath))
        {
            StatusMessage = AppMessages.NoSptInstallFolder;
            return;
        }

        var options = ConfigOptions.Effective();
        var entries = Entries.Select(e => e.Entry).ToList();

        var refreshed = await Task.Run(() =>
        {
            var installed = InstalledScan.Run(installPath);
            var discovered = ModConfigDiscovery.Find(installPath, installed, options);

            return entries
                .Select(entry => entry.Configs is not { Count: > 0 } configs
                    ? entry
                    : entry.WithConfigs(ListConfigCapture.Refresh(
                        configs,
                        ListConfigCapture.Capture(
                            installPath, entry, ModsFor(entry, installed), discovered, ListConfigCapture.OfferOf(configs), ConfigBaselines, options))))
                .ToList();
        });

        var changed = 0;
        for (var i = 0; i < Entries.Count && i < refreshed.Count; i++)
        {
            if (!ReferenceEquals(Entries[i].Entry, entries[i])) continue;
            if (ListConfigCapture.Same(entries[i].Configs, refreshed[i].Configs)) continue;

            Entries[i] = Row(refreshed[i]);
            changed++;
        }

        if (changed == 0)
        {
            StatusMessage = Strings.ModLists_ConfigsRefreshedNoChange;
            return;
        }

        UnsavedCount++;
        Notify();
        StatusMessage = Strings.ModLists_ConfigsRefreshed;
    }

    private bool ConfigsMayGoOut(ModList list)
    {
        if (list.ConfigsOff || !list.HasConfigs) return true;

        if (!ListConfigCapture.FitsList(list.Entries))
        {
            StatusMessage = TooLarge(list.Entries);
            return false;
        }

        var carried = list.Entries
            .Where(e => e.Configs is { Count: > 0 })
            .Select(e => (NameOf(e), (IReadOnlyList<ListConfigFile>)e.Configs!))
            .ToList();

        return ListConfigsPreviewWindow.Confirm(list.Name, carried);
    }

    private static string TooLarge(IEnumerable<ModListEntry> entries) =>
        Text(
            Strings.ModLists_ConfigsTooLargeFormat,
            DownloadQueueItemViewModel.SizeLabel(ListConfigCapture.SizeOf(entries)),
            DownloadQueueItemViewModel.SizeLabel(ListConfigCapture.MaxListBytes));

    private static List<InstalledMod> ModsFor(ModListEntry entry, IReadOnlyList<InstalledMod> installed)
    {
        var folders = new HashSet<string>(entry.Folders, StringComparer.OrdinalIgnoreCase);
        return installed.Where(m => folders.Contains(m.Name)).ToList();
    }
}
