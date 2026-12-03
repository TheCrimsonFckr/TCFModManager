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

    private sealed record ConfigScan(
        IReadOnlyList<InstalledMod> Installed,
        IReadOnlyList<ModConfigEntry> Discovered,
        IReadOnlyDictionary<string, ModConfigOptions> Options);

    private ConfigScan? _configScan;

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
        var (mods, captured) = await Task.Run(() =>
        {
            var installed = InstalledScan.Run(installPath);
            var found = ModsFor(entry.Entry, installed);
            return (found, ListConfigCapture.Capture(installPath, found, ModConfigDiscovery.Find(installPath, installed, options), options));
        });

        if (mods.Count == 0)
        {
            StatusMessage = Text(Strings.ModLists_ConfigsModNotInstalledFormat, entry.Name);
            return;
        }

        var chosen = IncludeConfigsWindow.Choose(entry.Name, entry.Entry.Configs, captured);

        if (chosen is null) return;
        if (chosen.Count == 0 && entry.Entry.Configs is not { Count: > 0 }) return;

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
                        ListConfigCapture.Capture(installPath, ModsFor(entry, installed), discovered, options))))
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

    private async Task ScanConfigFilesAsync()
    {
        var row = Selected;
        var installPath = AppServices.SptEnvironment.InstallPath;
        if (row is not { IsEditable: true } || string.IsNullOrWhiteSpace(installPath)) return;

        var options = ConfigOptions.Effective();
        var scan = await Task.Run(() =>
        {
            var installed = InstalledScan.Run(installPath);
            return new ConfigScan(installed, ModConfigDiscovery.Find(installPath, installed, options), options);
        });

        if (!ReferenceEquals(Selected, row)) return;

        _configScan = scan;

        for (var i = 0; i < Entries.Count; i++)
        {
            var hasFile = HasConfigFile(Entries[i].Entry);
            if (Entries[i].HasConfigFile != hasFile) Entries[i] = Entries[i] with { HasConfigFile = hasFile };
        }
    }

    private bool HasConfigFile(ModListEntry entry) =>
        _configScan is { } scan && ListConfigCapture.HasAny(ModsFor(entry, scan.Installed), scan.Discovered, scan.Options);

    private static List<InstalledMod> ModsFor(ModListEntry entry, IReadOnlyList<InstalledMod> installed)
    {
        var folders = new HashSet<string>(entry.Folders, StringComparer.OrdinalIgnoreCase);
        return installed.Where(m => folders.Contains(m.Name)).ToList();
    }
}
