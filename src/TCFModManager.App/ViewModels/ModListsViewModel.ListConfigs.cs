using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TCFModManager.App.Localization;
using TCFModManager.App.Services;
using TCFModManager.App.Views;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;

namespace TCFModManager.App.ViewModels;

public sealed partial class ListConfigModRow(string modKey, string name, Action<ListConfigModRow> changed) : ObservableObject
{
    private bool _notify;

    public string ModKey { get; } = modKey;

    public string Name { get; } = name;

    [ObservableProperty]
    private string _detail = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanMerge), nameof(CanReplace))]
    private bool _isTaking = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanReplace))]
    private bool _merges = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanMerge))]
    private bool _replaces;

    public bool CanMerge => IsTaking && !Replaces;

    public bool CanReplace => IsTaking && !Merges;

    [ObservableProperty]
    private bool _hasKept;

    public void Set(bool isTaking, bool takesWhole, bool hasKept, string detail)
    {
        _notify = false;
        IsTaking = isTaking;
        Merges = !takesWhole;
        Replaces = takesWhole;
        HasKept = hasKept;
        Detail = detail;
        _notify = true;
    }

    partial void OnIsTakingChanged(bool value)
    {
        if (_notify) changed(this);
    }

    partial void OnMergesChanged(bool value)
    {
        if (_notify && value) changed(this);
    }

    partial void OnReplacesChanged(bool value)
    {
        if (_notify && value) changed(this);
    }
}

public partial class ModListsViewModel
{
    private ListConfigData? _configData;
    private ListConfigListState? _configState;
    private ListConfigPlan? _configPlan;
    private bool _settingConfigs;

    public ObservableCollection<ListConfigModRow> ListConfigRows { get; } = [];

    public bool ShowsListConfigs => Selected is { IsEditable: false } row && row.List.HasConfigs;

    public string ListConfigsSummary
    {
        get
        {
            var taking = TakesListConfigs ? ListConfigRows.Count(r => r.IsTaking) : 0;
            return Strings.ModLists_ListConfigsSummary(ListConfigRows.Count, ListConfigRows.Count, taking);
        }
    }

    public bool TakesListConfigs
    {
        get => _configState?.Taking ?? true;
        set
        {
            if (_configState is null || _configData is null || value == _configState.Taking) return;

            if (!value && _configState.Files.Count > 0)
            {
                var answer = AskWindow.Show(new AskRequest
                {
                    Title = Strings.ModLists_ConfigsStopTitle,
                    Lead = Strings.ModLists_ConfigsStopLead,
                    First = Strings.ModLists_ConfigsStopKeep,
                    Second = Strings.ModLists_PutOriginalsBack,
                    Default = AskChoice.First,
                });

                if (answer == AskChoice.Cancel)
                {
                    OnPropertyChanged();
                    return;
                }

                if (answer == AskChoice.Second)
                {
                    RestoreOriginals(null);
                    return;
                }
            }

            _configState.Taking = value;
            SaveConfigState();
            _ = RefreshListConfigsAsync();
        }
    }

    public string? HeldConfigsLine => _configPlan?.HeldCount is > 0 and var held
        ? Text(Strings.ModLists_HeldConfigsFormat, held)
        : null;

    public bool HasConfigOriginals => _configState?.Files.Count > 0;

    private async Task RefreshListConfigsAsync()
    {
        var row = Selected;
        var installPath = AppServices.SptEnvironment.InstallPath;

        if (row is not { IsEditable: false } || !row.List.HasConfigs || string.IsNullOrWhiteSpace(installPath))
        {
            _configData = null;
            _configState = null;
            _configPlan = null;
            ListConfigRows.Clear();
            NotifyListConfigs();
            return;
        }

        var data = AppServices.ListConfigs.Load();
        var state = AppServices.ListConfigs.For(data, row.Id);
        var list = row.List;

        if (state.Take != ListConfigTake.Merge)
        {
            state.Take = ListConfigTake.Merge;
            AppServices.ListConfigs.Save(data);
        }

        var plan = await Task.Run(() =>
            ListConfigApplier.Plan(installPath, list, state, ModListService.MachineScope, InstalledScan.Run(installPath), ConfigBaselines));

        if (!ReferenceEquals(Selected, row)) return;

        _configData = data;
        _configState = state;
        _configPlan = plan;

        _settingConfigs = true;
        ListConfigRows.Clear();
        foreach (var entry in list.Entries.Where(e => e.Configs is { Count: > 0 }))
        {
            var modKey = ListConfigListState.ModKeyFor(entry);
            var configRow = new ListConfigModRow(modKey, NameOf(entry), ConfigRowChanged);
            configRow.Set(
                state.IsTakingFor(modKey),
                state.TakeFor(modKey) == ListConfigTake.Whole,
                plan.Actions.Any(a => a.ModKey == modKey && a.KeptUsers.Count > 0),
                RowDetail(plan, modKey));
            ListConfigRows.Add(configRow);
        }
        _settingConfigs = false;

        NotifyListConfigs();
    }

    private void ConfigRowChanged(ListConfigModRow row)
    {
        OnPropertyChanged(nameof(ListConfigsSummary));
        if (_settingConfigs || _configState is null) return;

        var taking = _configState.NotTakingForMods.FindIndex(k => string.Equals(k, row.ModKey, StringComparison.OrdinalIgnoreCase));

        if (!row.IsTaking && taking < 0)
        {
            var hasFiles = _configState.Files.Any(f => string.Equals(f.ModKey, row.ModKey, StringComparison.OrdinalIgnoreCase));
            if (hasFiles)
            {
                var answer = AskWindow.Show(new AskRequest
                {
                    Title = Strings.ModLists_ConfigsStopTitle,
                    Lead = Strings.ModLists_ConfigsStopLead,
                    First = Strings.ModLists_ConfigsStopKeep,
                    Second = Strings.ModLists_PutOriginalsBack,
                    Default = AskChoice.First,
                });

                if (answer == AskChoice.Cancel)
                {
                    _ = RefreshListConfigsAsync();
                    return;
                }

                if (answer == AskChoice.Second)
                {
                    RestoreOriginals([row.ModKey]);
                    return;
                }
            }

            _configState.NotTakingForMods.Add(row.ModKey);
        }
        else if (row.IsTaking && taking >= 0)
        {
            _configState.NotTakingForMods.RemoveAt(taking);
        }

        var take = row.Replaces ? ListConfigTake.Whole : ListConfigTake.Merge;
        if (take == _configState.Take) _configState.TakeForMod.Remove(row.ModKey);
        else _configState.TakeForMod[row.ModKey] = take;

        SaveConfigState();
        _ = RefreshListConfigsAsync();
    }

    [RelayCommand]
    private async Task UseListsValuesAsync(ListConfigModRow? row)
    {
        if (row is null || _configState is null || _configPlan is null) return;

        ListConfigApplier.UseListsValues(_configPlan, _configState, row.ModKey);
        SaveConfigState();
        await RefreshListConfigsAsync();
    }

    [RelayCommand]
    private async Task ApplyListConfigsAsync()
    {
        if (Selected is not { } row) return;

        StatusMessage = await ApplyListConfigsCoreAsync(row.List) ?? Strings.ModLists_ConfigsUpToDate;
        await RefreshListConfigsAsync();
    }

    [RelayCommand]
    private void PutConfigOriginalsBack()
    {
        if (Selected is not { } row || _configState is null) return;

        var answer = AskWindow.Show(new AskRequest
        {
            Title = Strings.ModLists_ConfigsOriginalsAskTitle,
            Lead = Text(Strings.ModLists_ConfigsOriginalsAskLeadFormat, row.Name),
            First = Strings.ModLists_PutOriginalsBack,
            Default = AskChoice.Cancel,
        });

        if (answer == AskChoice.First) RestoreOriginals(null);
    }

    private void RestoreOriginals(IReadOnlyCollection<string>? modKeys)
    {
        if (Selected is not { } row || _configState is null) return;

        var installPath = AppServices.SptEnvironment.InstallPath;
        if (string.IsNullOrWhiteSpace(installPath)) return;

        if (ModInstallService.RunningBlockers(installPath).Count > 0)
        {
            StatusMessage = Strings.ModLists_ConfigsWaitForSpt;
            OnPropertyChanged(nameof(TakesListConfigs));
            return;
        }

        var result = ListConfigApplier.RestoreOriginals(installPath, _configState, AppServices.ListConfigs.OriginalsDirectory(row.Id), modKeys);
        SaveConfigState();

        AppLog.Info("ListConfigs", $"put back {result.Restored.Count} original(s) for \"{row.Name}\", {result.Failed.Count} failed");

        StatusMessage = result.Failed.Count > 0
            ? Text(Strings.ModLists_ConfigsRestoreFailedFormat, string.Join(Strings.Common_ListSeparator, result.Failed))
            : Text(Strings.ModLists_ConfigsRestoredFormat, result.Restored.Count);

        _ = RefreshListConfigsAsync();
    }

    private async Task<string?> ApplyListConfigsCoreAsync(ModList list)
    {
        if (list.IsEditable || !list.HasConfigs) return null;

        var installPath = AppServices.SptEnvironment.InstallPath;
        if (string.IsNullOrWhiteSpace(installPath)) return null;

        if (ModInstallService.RunningBlockers(installPath).Count > 0) return Strings.ModLists_ConfigsWaitForSpt;

        var data = AppServices.ListConfigs.Load();
        var state = AppServices.ListConfigs.For(data, list.Id);
        if (!state.Taking) return null;

        var result = await Task.Run(() =>
        {
            var plan = ListConfigApplier.Plan(
                installPath, list, state, ModListService.MachineScope, InstalledScan.Run(installPath), ConfigBaselines);
            return ListConfigApplier.Apply(
                installPath, plan, state, AppServices.ListConfigs.OriginalsDirectory(list.Id), DateTimeOffset.Now);
        });

        AppServices.ListConfigs.Save(data);

        AppLog.Info("ListConfigs", $"\"{list.Name}\": wrote {result.Written.Count} config file(s), {result.Failed.Count} failed");
        foreach (var (action, failure) in result.Failed) AppLog.Warn("ListConfigs", $"{action.FullPath}: {failure}");

        if (result.Failed.Count > 0) return Text(Strings.ModLists_ConfigsFailedFormat, result.Written.Count, result.Failed.Count);
        return result.Written.Count > 0 ? Text(Strings.ModLists_ConfigsAppliedFormat, result.Written.Count) : null;
    }

    private void SaveConfigState()
    {
        if (_configData is not null) AppServices.ListConfigs.Save(_configData);
    }

    private void NotifyListConfigs()
    {
        OnPropertyChanged(nameof(ShowsListConfigs));
        OnPropertyChanged(nameof(TakesListConfigs));
        OnPropertyChanged(nameof(HeldConfigsLine));
        OnPropertyChanged(nameof(HasConfigOriginals));
        OnPropertyChanged(nameof(ListConfigsSummary));
    }

    private static string RowDetail(ListConfigPlan plan, string modKey)
    {
        var actions = plan.Actions.Where(a => a.ModKey == modKey).ToList();
        var notes = plan.Notes.Where(n => n.ModKey == modKey).ToList();
        var parts = new List<string>();

        if (notes.Any(n => n.Kind == ListConfigNoteKind.NotTaking)) return Strings.ModLists_ConfigRowNotTaking;
        if (notes.Count > 0 && notes.All(n => n.Kind == ListConfigNoteKind.NotForThisMachine)) return Strings.ModLists_ConfigRowNotHere;

        var setting = actions.Where(a => a.Changes).Sum(a => a.Applied.Count);
        if (setting > 0) parts.Add(Text(Strings.ModLists_ConfigRowSetFormat, setting));

        var kept = actions.Sum(a => a.KeptUsers.Count) + notes.Count(n => n.Kind == ListConfigNoteKind.DocumentKept);
        if (kept > 0) parts.Add(Text(Strings.ModLists_ConfigRowKeptFormat, kept));

        if (notes.Any(n => n.Kind == ListConfigNoteKind.WaitsForInstall)) parts.Add(Strings.ModLists_ConfigRowWaits);

        var held = notes.Count(n => n.Kind == ListConfigNoteKind.Held);
        if (held > 0) parts.Add(Text(Strings.ModLists_ConfigRowHeldFormat, held));

        var skipped = notes.Count(n => n.Kind is ListConfigNoteKind.Refused or ListConfigNoteKind.Unreadable or ListConfigNoteKind.NoFileToMerge);
        if (skipped > 0) parts.Add(Text(Strings.ModLists_ConfigRowSkippedFormat, skipped));

        if (parts.Count == 0) parts.Add(Strings.ModLists_ConfigRowUpToDate);

        return string.Join(Strings.Common_FactSeparator, parts);
    }
}
