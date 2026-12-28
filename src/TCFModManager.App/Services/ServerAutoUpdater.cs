using System.Globalization;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TCFModManager.App.Localization;
using TCFModManager.Core.Models;
using TCFModManager.Core.ServerMap;
using TCFModManager.Core.Services;

namespace TCFModManager.App.Services;

public sealed record ServerAutoUpdatePage(string Name, string? Url);

public enum KeepUpAskKind
{
    NotPublished,
    NotForSpt,
    InProfiles,
    Downgrade,
    Conflict,
    ConfigKept,
    NoFitForParent,
}

public sealed record KeepUpAsk(KeepUpAskKind Kind, string Name, string Text, string YesLabel, string NoLabel)
{
    public string Key => $"{Kind}:{Name.ToLowerInvariant()}";

    // For a Conflict: the undo point of the run that caused it.
    public Guid? UndoPoint { get; init; }
}

public sealed record ServerAutoUpdateRun
{
    public required DateTimeOffset At { get; init; }
    public required string ListName { get; init; }
    public required int Revision { get; init; }
    public bool Finished { get; init; }
    public ModListStop? Stopped { get; init; }
    public IReadOnlyList<string> Installed { get; init; } = [];
    public IReadOnlyList<string> Updated { get; init; } = [];
    public IReadOnlyList<string> TurnedOff { get; init; } = [];
    public IReadOnlyList<string> Dropped { get; init; } = [];
    public IReadOnlyList<string> WaitingForSpt { get; init; } = [];
    public IReadOnlyList<string> LeftDisabled { get; init; } = [];
    public IReadOnlyList<ModListFetchFailure> Failed { get; init; } = [];
    public IReadOnlyList<ServerAutoUpdatePage> Pages { get; init; } = [];
    public IReadOnlyList<KeepUpAsk> Asks { get; init; } = [];

    public IReadOnlyList<string> ConfigsUpdated { get; init; } = [];

    public bool ConfigsWaitForSpt { get; init; }

    public bool CarriesConfigs { get; init; }

    public bool TakingConfigs { get; init; }

    public int ConfigsHeld { get; init; }

    public bool ChangedAnything => Installed.Count + Updated.Count + TurnedOff.Count + Dropped.Count + ConfigsUpdated.Count > 0;

    public bool IsWaiting => Stopped == ModListStop.InstallInUse || WaitingForSpt.Count > 0;
}

public sealed partial class ServerAutoUpdater : LocalizedViewModel
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(5);

    private readonly SettingsService _settings = new();
    private readonly HashSet<string> _failedThisSession = [];
    private readonly Dictionary<string, bool> _answers = new(StringComparer.Ordinal);
    private readonly KeepUpUndo _undo = new();
    private readonly Dictionary<string, ModListAction> _profileActions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ProfileCleanOffer> _cleanOffers = new(StringComparer.OrdinalIgnoreCase);
    private string? _answersKey;
    private bool _polling;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    [NotifyPropertyChangedFor(nameof(PreLaunchNote))]
    private bool _isRunning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    private bool _isUndoing;

    [ObservableProperty]
    private string? _undoProblem;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    [NotifyPropertyChangedFor(nameof(PreLaunchNote))]
    [NotifyPropertyChangedFor(nameof(Pages))]
    [NotifyPropertyChangedFor(nameof(HasPages))]
    [NotifyPropertyChangedFor(nameof(ConfigsLine))]
    private ServerAutoUpdateRun? _lastRun;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAsks))]
    [NotifyPropertyChangedFor(nameof(AsksNote))]
    [NotifyPropertyChangedFor(nameof(PreLaunchNote))]
    private IReadOnlyList<KeepUpAsk> _asks = [];

    // OPEN-81 Q7, set by HeadlessRestarter.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    private DateTimeOffset? _headlessRestartedAt;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    private bool _isWaitingForHeadlessRaid;

    // A run whose installs are all waiting for SPT to close: nothing more happens until it does.
    public bool IsOnlyWaitingForSpt
    {
        get
        {
            if (!IsRunning) return false;
            var unfinished = AppServices.DownloadQueue.Items.Where(i => !i.IsFinished).ToList();
            return unfinished.Count > 0 && unfinished.All(i => i.IsWaitingForSpt);
        }
    }

    public ServerAutoUpdater()
    {
        if (Application.Current?.Dispatcher is { } dispatcher)
            _ = new DispatcherTimer(PollInterval, DispatcherPriority.Background, OnPollTick, dispatcher);
    }

    public string? Summary
    {
        get
        {
            if (IsUndoing) return Strings.KeepUp_Undoing;
            if (IsRunning) return IsWaitingForHeadlessRaid ? Strings.KeepUp_Running + Environment.NewLine + Strings.KeepUp_HeadlessWaitingForRaid : Strings.KeepUp_Running;
            if (LastRun is not { } run) return null;

            var when = ClockText.DateAndTime(run.At);
            var details = new List<string>();

            Add(details, Strings.KeepUp_Installed, run.Installed);
            Add(details, Strings.KeepUp_Updated, run.Updated);
            Add(details, Strings.KeepUp_TurnedOff, run.TurnedOff);
            Add(details, Strings.KeepUp_Dropped, run.Dropped);
            Add(details, Strings.KeepUp_WaitingForSpt, run.WaitingForSpt);
            Add(details, Strings.KeepUp_LeftDisabled, run.LeftDisabled);
            Add(details, Strings.KeepUp_Undone, [.. _undo.Held]);
            if (run.Failed.Count > 0)
                details.Add(LocalizationService.Text(Strings.KeepUp_Failed, string.Concat(run.Failed
                    .OrderBy(f => f.ModName, StringComparer.OrdinalIgnoreCase)
                    .Select(f => Environment.NewLine + "    " + LocalizationService.Text(Strings.ModLists_FetchFailureFormat, f.ModName, f.Reason)))));
            Add(details, Strings.KeepUp_ConfigsUpdated, run.ConfigsUpdated);
            if (run.ConfigsWaitForSpt) details.Add(Strings.ModLists_ConfigsWaitForSpt);

            var first = run.Finished && details.Count == 0
                ? LocalizationService.Text(Strings.KeepUp_UpToDateFormat, run.Revision, when)
                : LocalizationService.Text(Strings.KeepUp_SummaryFormat, when, run.Revision);

            details.Insert(0, first);
            if (HeadlessRestartedAt is { } restarted) details.Add(LocalizationService.Text(Strings.KeepUp_HeadlessRestartedFormat, ClockText.DateAndTime(restarted)));
            if (IsWaitingForHeadlessRaid) details.Add(Strings.KeepUp_HeadlessWaitingForRaid);
            return string.Join(Environment.NewLine, details);
        }
    }

    public bool HasAsks => Asks.Count > 0;

    public string? AsksNote => Asks.Count > 0 ? LocalizationService.Text(Strings.KeepUp_NeedsYouCount, Asks.Count) : null;

    public string? PreLaunchNote =>
        IsRunning ? Strings.KeepUp_PreLaunchRunning
        : Asks.Count > 0 ? LocalizationService.Text(Strings.KeepUp_PreLaunchAsks, Asks.Count)
        : LastRun is { WaitingForSpt.Count: > 0 } run ? LocalizationService.Text(Strings.KeepUp_PreLaunchWaiting, Names(run.WaitingForSpt))
        : null;

    public IReadOnlyList<ServerAutoUpdatePage> Pages =>
        LastRun?.Pages.Where(p => !string.IsNullOrWhiteSpace(p.Url)).ToList() ?? [];

    public bool HasPages => Pages.Count > 0;

    [RelayCommand]
    private void OpenPage(string? url)
    {
        if (!string.IsNullOrWhiteSpace(url)) MarkupActions.OpenInBrowser(url);
    }

    [RelayCommand]
    private async Task AnswerYesAsync(KeepUpAsk? ask)
    {
        if (ask is null || IsRunning) return;

        UndoProblem = null;

        if (ask.Kind == KeepUpAskKind.Conflict)
        {
            await UndoRunAsync(ask);
            return;
        }

        if (ask.Kind == KeepUpAskKind.ConfigKept)
        {
            if (_configKeys.TryGetValue(ask.Name, out var modKey) && AppServices.ServerMap.List is { } served)
                await UseListsValuesAsync(served, modKey);

            Drop(ask);
            AppLog.Info("ServerMap", $"keep up: the list's config values for {ask.Name}");
            await RunNowAsync(AppServices.ServerMap.List);
            return;
        }

        if (ask.Kind == KeepUpAskKind.InProfiles && _profileActions.TryGetValue(ask.Name, out var action))
        {
            var offer = await ProfileCleanOffer.ForListAsync(AppServices.SptEnvironment.InstallPath ?? "", [action]);
            if (!offer.IsEmpty && !ProfileItemsWarning.Confirm(offer, Strings.ProfileItems_ApplyAnyway)) return;
            _cleanOffers[ask.Name] = offer;
        }

        _answers[ask.Key] = true;
        Drop(ask);
        AppLog.Info("ServerMap", $"keep up: yes to {ask.Kind} for {ask.Name}");
        await RunNowAsync(AppServices.ServerMap.List);
    }

    [RelayCommand]
    private void AnswerNo(KeepUpAsk? ask)
    {
        if (ask is null || IsUndoing) return;

        UndoProblem = null;

        if (ask.Kind != KeepUpAskKind.Conflict) _answers[ask.Key] = false;
        Drop(ask);
        AppLog.Info("ServerMap", $"keep up: no to {ask.Kind} for {ask.Name}");
    }

    public static bool AppliesHere(ModList list) =>
        list is { Origin: ModListOrigin.Server, IsEditable: false }
        && AppServices.ModLists.GetPublished() is null
        && !ServerMapReporting.HostsServerMap(AppServices.SptEnvironment.InstallPath);

    public static bool KeepsUp(ModList? list) =>
        list is not null
        && AppServices.ServerMap.KeepUpWithServer
        && AppServices.ServerMap.List?.Id == list.Id
        && AppliesHere(list);

    public void ForgetFailures() => _failedThisSession.Clear();

    public async Task RunNowAsync(ModList? list)
    {
        ForgetFailures();
        await RunAsync(list);
    }

    public async Task RunAsync(ModList? list)
    {
        if (list is null || IsRunning || !AppliesHere(list)) return;
        if (!_settings.Load().ServerMap.KeepUpWithServer) return;

        var key = KeyFor(list);
        if (_failedThisSession.Contains(key)) return;

        if (AppServices.BrokenModFinder is { IsRunning: true } or { IsInterrupted: true })
        {
            AppLog.Debug("ServerMap", $"keep up: \"{list.Name}\" revision {list.Revision} waits - Find the broken mod is in progress");
            return;
        }

        if (_answersKey != key)
        {
            _answersKey = key;
            _answers.Clear();
            _undo.Release();
            _cleanOffers.Clear();
            Asks = [];
            UndoProblem = null;
        }

        IsRunning = true;

        try
        {
            var previous = LastRun;
            var run = await ApplyAsync(list);
            run = await ApplyConfigsAsync(list, run);
            LastRun = run;
            Asks = run.Asks;
            Tell(run, previous);

            if (run.ChangedAnything) _ = AppServices.ServerMap.RefreshAfterModsChangedAsync();

            if (!run.Finished && !run.IsWaiting) _failedThisSession.Add(key);
        }
        catch (Exception ex)
        {
            _failedThisSession.Add(key);
            AppLog.Error("ServerMap", $"keep up: \"{list.Name}\" revision {list.Revision} failed", ex);
        }
        finally
        {
            IsRunning = false;
        }
    }

    private async void OnPollTick(object? sender, EventArgs e)
    {
        if (_polling || IsRunning) return;
        _polling = true;

        try
        {
            var stored = _settings.Load().ServerMap;
            if (stored.KeepUpWithServer && stored.ShowPage && !string.IsNullOrWhiteSpace(stored.Host))
                await AppServices.ServerMap.KeepUpPollAsync();
        }
        catch (Exception ex)
        {
            AppLog.Warn("ServerMap", $"keep up: the 5-minute check failed: {ex.Message}");
        }
        finally
        {
            _polling = false;
        }
    }

    private async Task<ServerAutoUpdateRun> ApplyAsync(ModList list)
    {
        var run = new ServerAutoUpdateRun { At = DateTimeOffset.Now, ListName = list.Name, Revision = list.Revision };

        var preview = await AppServices.ModListWorkflow.PreviewAsync(list);
        if (preview is null)
        {
            AppLog.Warn("ServerMap", $"keep up: \"{list.Name}\" revision {list.Revision} - couldn't read the install");
            return run;
        }

        var installedHere = preview.Install.Candidates
            .Where(c => c.ModId is not null)
            .Select(c => KeepUpInstalls.Key(c.ModId!.Value, c.IsAddon))
            .ToHashSet(StringComparer.Ordinal);
        var ours = AppServices.KeepUpInstalls.For(list.Id).Where(installedHere.Contains).ToHashSet(StringComparer.Ordinal);
        var dropped = DroppedFrom(list, preview.Install.Candidates, ours);
        if (dropped.Count > 0) preview = preview with { Plan = WithDisables(preview.Plan, dropped) };
        var droppedNames = dropped.Select(a => a.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var asks = new Dictionary<string, KeepUpAsk>(StringComparer.Ordinal);
        foreach (var held in Asks.Where(a => a.Kind is KeepUpAskKind.NotPublished or KeepUpAskKind.NotForSpt or KeepUpAskKind.Conflict or KeepUpAskKind.NoFitForParent))
            asks[held.Key] = held;

        var spt = AppServices.SptEnvironment.InstalledVersion ?? "?";

        foreach (var down in preview.Plan.Update.Where(a => a.IsDowngrade && Answer(KeepUpAskKind.Downgrade, a.Name) is null))
        {
            Ask(asks, KeepUpAskKind.Downgrade, down.Name,
                LocalizationService.Text(Strings.KeepUp_AskDowngradeFormat, down.Name, down.TargetVersion ?? "?", down.InstalledVersion ?? "?"),
                Strings.KeepUp_AskMoveBack);
        }

        var inProfiles = await InProfilesAsync(preview.Install.InstallPath, [.. preview.Plan.Disable]);
        foreach (var name in inProfiles.Where(n => Answer(KeepUpAskKind.InProfiles, n) is null))
        {
            Ask(asks, KeepUpAskKind.InProfiles, name,
                LocalizationService.Text(Strings.KeepUp_AskInProfilesFormat, name), Strings.KeepUp_AskTurnOff);
        }

        run = run with { LeftDisabled = [.. preview.Plan.Enable.Select(a => a.Name).Except(_undo.Held, StringComparer.OrdinalIgnoreCase)] };

        var plan = Unattended(preview.Plan, inProfiles);
        var disables = plan.Disable.Select(a => a.Name).ToList();

        if (disables.Count > 0 && ModInstallService.RunningBlockers(preview.Install.InstallPath).Count > 0)
        {
            run = run with { WaitingForSpt = disables };
            plan = Only(plan, kind => kind != ModListActionKind.Disable);
            disables = [];
        }

        if (plan.IsNoOp)
        {
            run = run with { Finished = run.WaitingForSpt.Count == 0, Asks = [.. asks.Values] };
            if (run.Finished) AppServices.ModLists.SetActiveServer(list.Id);
            Log(run);
            return run;
        }

        var pages = new List<ServerAutoUpdatePage>();
        var askedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var approvedIncompatible = new List<string>();

        var prompts = new ModListPrompts(
            changes =>
            {
                var approved = new List<ModListVersionChange>();
                foreach (var change in changes)
                {
                    if (change.InstallAnyway)
                    {
                        switch (Answer(KeepUpAskKind.NoFitForParent, change.Action.Name))
                        {
                            case true:
                                approved.Add(change);
                                break;
                            case null:
                                askedNames.Add(change.Action.Name);
                                Ask(asks, KeepUpAskKind.NoFitForParent, change.Action.Name,
                                    LocalizationService.Text(Strings.KeepUp_AskNoFitFormat, change.Action.Name, change.ParentName, change.ParentVersion, change.Available.Version ?? "?"),
                                    Strings.KeepUp_AskInstallAnyway);
                                break;
                        }

                        continue;
                    }

                    switch (Answer(KeepUpAskKind.NotPublished, change.Action.Name))
                    {
                        case true:
                            approved.Add(change);
                            break;
                        case null:
                            askedNames.Add(change.Action.Name);
                            Ask(asks, KeepUpAskKind.NotPublished, change.Action.Name,
                                LocalizationService.Text(Strings.KeepUp_AskNotPublishedFormat, change.Action.Name, change.Wanted, change.Available.Version ?? "?"),
                                Strings.KeepUp_AskInstall);
                            break;
                    }
                }
                return approved;
            },
            downloads =>
            {
                pages.AddRange(downloads.Select(d => new ServerAutoUpdatePage(d.Target.Name, d.Target.DetailUrl)));
                return true;
            },
            downloads =>
            {
                foreach (var d in downloads.Where(d => Answer(KeepUpAskKind.NotForSpt, d.Action.Name) is null))
                {
                    askedNames.Add(d.Action.Name);
                    Ask(asks, KeepUpAskKind.NotForSpt, d.Action.Name,
                        LocalizationService.Text(Strings.KeepUp_AskNotForSptFormat, d.Action.Name, d.Version.Version ?? "?", spt),
                        Strings.KeepUp_AskInstallAnyway);
                }

                approvedIncompatible.AddRange(downloads.Where(d => Answer(KeepUpAskKind.NotForSpt, d.Action.Name) == true).Select(d => d.Action.Name));
                return downloads.All(d => Answer(KeepUpAskKind.NotForSpt, d.Action.Name) == true)
                    ? IncompatibleAnswer.InstallAll
                    : IncompatibleAnswer.SkipThese;
            });

        var result = await AppServices.ModListWorkflow.ApplyAsync(preview with { Plan = plan }, prompts, carryOn: false);

        var failed = result.Fetched.Failed
            .Where(f => !askedNames.Contains(f.ModName)
                        && Answer(KeepUpAskKind.NotPublished, f.ModName) != false
                        && Answer(KeepUpAskKind.NotForSpt, f.ModName) != false
                        && Answer(KeepUpAskKind.NoFitForParent, f.ModName) != false
                        && !approvedIncompatible.Contains(f.ModName, StringComparer.OrdinalIgnoreCase))
            .ToList();
        var onlyHeld = result.Stopped == ModListStop.FetchFailed && failed.Count == 0;
        var stopped = result.Stopped;
        IReadOnlyList<string> turnedOff = result.Completed ? disables : [];
        var undoPoint = result.ReplacesUndoPoint ? result.Snapshot : null;

        if (onlyHeld && disables.Count > 0)
        {
            var second = await AppServices.ModListWorkflow.ApplyAsync(
                preview with { Plan = Only(plan, kind => kind == ModListActionKind.Disable) },
                ModListPrompts.Reject,
                takeSnapshot: undoPoint is null,
                carryOn: false);

            if (second.ReplacesUndoPoint) undoPoint = second.Snapshot;

            if (second.Completed) turnedOff = disables;
            else if (second.Stopped == ModListStop.InstallInUse) run = run with { WaitingForSpt = disables };
            else stopped = second.Stopped;
        }
        else if (result.Stopped == ModListStop.InstallInUse && disables.Count > 0)
        {
            run = run with { WaitingForSpt = disables };
        }

        foreach (var name in turnedOff.Where(_cleanOffers.ContainsKey))
        {
            if (await _cleanOffers[name].CleanAsync() is { } cleaned) AppLog.Info("ServerMap", $"keep up: {cleaned}");
            _cleanOffers.Remove(name);
        }

        var finished = (result.Completed || onlyHeld) && turnedOff.Count == disables.Count && run.WaitingForSpt.Count == 0;

        if (finished && !result.Completed) AppServices.ModLists.SetActiveServer(list.Id);

        var installed = result.Fetched.Fetched.Where(a => a.Kind == ModListActionKind.Install).ToList();
        var updated = result.Fetched.Fetched.Where(a => a.Kind != ModListActionKind.Install).ToList();

        ours.UnionWith(installed.Where(a => a.ModId is not null).Select(a => KeepUpInstalls.Key(a.ModId!.Value, a.IsAddon)));
        ours.ExceptWith(dropped.Where(a => turnedOff.Contains(a.Name, StringComparer.OrdinalIgnoreCase)).Select(a => KeepUpInstalls.Key(a.ModId!.Value, a.IsAddon)));
        AppServices.KeepUpInstalls.Set(list.Id, ours);

        _undo.Ran(undoPoint, [.. installed.Select(a => a.Name), .. updated.Select(a => a.Name), .. turnedOff]);

        if (installed.Count + updated.Count > 0)
            await AskAboutConflictsAsync(asks, preview.Install.InstallPath, [.. installed, .. updated], undoPoint?.Id);

        run = run with
        {
            Finished = finished,
            Stopped = finished ? null : stopped,
            Installed = [.. installed.Select(a => a.Name)],
            Updated = [.. updated.Select(a => a.Name)],
            TurnedOff = [.. turnedOff.Where(n => !droppedNames.Contains(n))],
            Dropped = [.. turnedOff.Where(droppedNames.Contains)],
            Failed = failed,
            Pages = pages,
            Asks = [.. asks.Values],
        };

        Log(run);
        return run;
    }

    private static List<ModListAction> DroppedFrom(ModList list, IReadOnlyList<ModListCandidate> candidates, IReadOnlySet<string> ours)
    {
        if (ours.Count == 0) return [];

        var onList = list.Entries
            .Where(e => e.ModId is not null)
            .Select(e => KeepUpInstalls.Key(e.ModId!.Value, e.IsAddon))
            .ToHashSet(StringComparer.Ordinal);
        var pins = AppServices.ModLists.GetPins();

        return
        [
            .. candidates
                .Where(c => c is { ModId: not null, IsDisabled: false, CanBeDisabled: true }
                    && ours.Contains(KeepUpInstalls.Key(c.ModId!.Value, c.IsAddon))
                    && !onList.Contains(KeepUpInstalls.Key(c.ModId!.Value, c.IsAddon))
                    && !ModListPlanner.IsPinned(c, pins))
                .Select(c => new ModListAction
                {
                    Kind = ModListActionKind.Disable,
                    Name = c.Name.Trim(),
                    Installed = c,
                    ModId = c.ModId,
                    IsAddon = c.IsAddon,
                    InstalledVersion = c.Version,
                }),
        ];
    }

    private static ModListPlan WithDisables(ModListPlan plan, IReadOnlyList<ModListAction> disables) => new()
    {
        ListId = plan.ListId,
        ListName = plan.ListName,
        Policy = plan.Policy,
        Actions = [.. plan.Actions, .. disables],
    };

    private ModListPlan Unattended(ModListPlan plan, IReadOnlySet<string> inProfiles) => new()
    {
        ListId = plan.ListId,
        ListName = plan.ListName,
        Policy = plan.Policy,
        Actions = [.. plan.Actions.Select(a => Held(a, inProfiles) ? a with { Kind = ModListActionKind.Keep, NeedsUpdateAfterEnable = false } : a)],
    };

    private bool Held(ModListAction action, IReadOnlySet<string> inProfiles) => _undo.IsHeld(action) || action.Kind switch
    {
        ModListActionKind.Enable => true,
        ModListActionKind.Update when action.IsDowngrade => Answer(KeepUpAskKind.Downgrade, action.Name) != true,
        ModListActionKind.Disable => inProfiles.Contains(action.Name) && Answer(KeepUpAskKind.InProfiles, action.Name) != true,
        ModListActionKind.Install or ModListActionKind.Update =>
            Answer(KeepUpAskKind.NotPublished, action.Name) == false
            || Answer(KeepUpAskKind.NotForSpt, action.Name) == false
            || Answer(KeepUpAskKind.NoFitForParent, action.Name) == false
            || Asks.Any(a => a.Kind is KeepUpAskKind.NotPublished or KeepUpAskKind.NotForSpt or KeepUpAskKind.NoFitForParent
                             && string.Equals(a.Name, action.Name, StringComparison.OrdinalIgnoreCase)),
        _ => false,
    };

    private static ModListPlan Only(ModListPlan plan, Func<ModListActionKind, bool> keeps) => new()
    {
        ListId = plan.ListId,
        ListName = plan.ListName,
        Policy = plan.Policy,
        Actions = [.. plan.Actions.Select(a => keeps(a.Kind) ? a : a with { Kind = ModListActionKind.Keep })],
    };

    private async Task<IReadOnlySet<string>> InProfilesAsync(string installPath, IReadOnlyList<ModListAction> disabling)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (disabling.Count == 0) return names;

        var offer = await ProfileCleanOffer.ForListAsync(installPath, disabling);
        foreach (var name in offer.Losses.Select(l => l.ModName).Concat(offer.AddingValues)) names.Add(name);

        foreach (var action in disabling.Where(a => names.Contains(a.Name))) _profileActions[action.Name] = action;
        return names;
    }

    private static async Task AskAboutConflictsAsync(
        Dictionary<string, KeepUpAsk> asks, string installPath, IReadOnlyList<ModListAction> changed, Guid? undoPoint)
    {
        var ids = changed.Where(a => a.ModId is not null).Select(a => a.ModId!.Value).ToHashSet();
        if (ids.Count == 0) return;

        try
        {
            var (cards, conflicts) = await ModConflicts.ScanAsync(installPath);

            foreach (var conflict in conflicts)
            {
                var caused = conflict.Members
                    .Select(m => m.ModIndex < cards.Count ? cards[m.ModIndex] : null)
                    .FirstOrDefault(c => c?.ModId is { } id && ids.Contains(id));
                if (caused is null) continue;

                Ask(asks, KeepUpAskKind.Conflict, LocalizationService.Text(Strings.KeepUp_AskConflictNameFormat, caused.Name, conflict.Identifier),
                    LocalizationService.Text(Strings.KeepUp_AskConflictFormat, ModConflicts.Explanation(conflict)), Strings.KeepUp_AskUndo, undoPoint);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("ServerMap", $"keep up: conflict check failed: {ex.Message}");
        }
    }

    private static ModListPrompts UndoPrompts { get; } = new(
        changes => [.. changes.Where(c => c.InstallAnyway)],
        _ => true,
        _ => IncompatibleAnswer.InstallAll);

    private async Task UndoRunAsync(KeepUpAsk ask)
    {
        if (!_undo.CanUndo(ask.UndoPoint, AppServices.ModLists.GetSnapshot()))
        {
            AppLog.Info("ServerMap", $"keep up: can't undo the update behind {ask.Name}, its undo point has been replaced");
            UndoProblem = LocalizationService.Text(Strings.ModLists_UndoFailedFormat, Strings.KeepUp_UndoReplaced);
            return;
        }

        IsUndoing = true;
        IsRunning = true;

        try
        {
            var outcome = await ListApplyRun.UndoAsync(UndoPrompts, _ => { });
            if (outcome.End == ListUndoEnd.TurnedDown) return;

            if (outcome.Result is not { } result)
            {
                UndoProblem = LocalizationService.Text(Strings.ModLists_UndoFailedFormat, Strings.KeepUp_UndoReplaced);
                return;
            }

            if (result.Completed)
            {
                _undo.Undone();
                Asks = [.. Asks.Where(a => a.UndoPoint != ask.UndoPoint)];
                AppLog.Info("ServerMap", $"keep up: undid the last automatic update - fetched {result.Fetched.Fetched.Count}, "
                    + $"enabled {result.Enabled.Moved.Count}, disabled {result.Disabled.Moved.Count}");
            }
            else
            {
                _undo.Hold(result.Fetched.Fetched.Select(a => a.Name));
                if (result.Moves.Count > 0) await ListApplyRun.RevertMovesAsync(result.Moves, _ => { });

                UndoProblem = LocalizationService.Text(Strings.ModLists_UndoFailedFormat, ModListProblems.Describe(result) + ListApplyRun.FailureDetail(result));
                AppLog.Warn("ServerMap", $"keep up: couldn't undo the last automatic update ({result.Stopped}) - "
                    + $"{result.Fetched.Fetched.Count} fetched, {result.Fetched.Failed.Count} failed");
            }

            if (result.Completed || result.Fetched.Fetched.Count > 0) _ = AppServices.ServerMap.RefreshAfterModsChangedAsync();
        }
        catch (Exception ex)
        {
            AppLog.Error("ServerMap", "keep up: undoing the last automatic update failed", ex);
            UndoProblem = LocalizationService.Text(Strings.ModLists_UndoFailedFormat, Strings.ModListApply_Stopped);
        }
        finally
        {
            IsUndoing = false;
            IsRunning = false;
        }
    }

    private bool? Answer(KeepUpAskKind kind, string name) =>
        _answers.TryGetValue($"{kind}:{name.ToLowerInvariant()}", out var yes) ? yes : null;

    private static void Ask(Dictionary<string, KeepUpAsk> asks, KeepUpAskKind kind, string name, string text, string yes, Guid? undoPoint = null)
    {
        var ask = new KeepUpAsk(kind, name, text, yes, kind == KeepUpAskKind.Conflict ? Strings.KeepUp_AskKeep : Strings.KeepUp_AskSkip)
        {
            UndoPoint = undoPoint,
        };
        asks[ask.Key] = ask;
    }

    private void Drop(KeepUpAsk ask) => Asks = [.. Asks.Where(a => a.Key != ask.Key)];

    private static string KeyFor(ModList list) => $"{list.Id}:{list.Revision}";

    private static void Tell(ServerAutoUpdateRun run, ServerAutoUpdateRun? previous)
    {
        var changed = run.ChangedAnything
            || Differs(run.WaitingForSpt, previous?.WaitingForSpt)
            || Differs([.. run.Asks.Select(a => a.Key)], previous?.Asks.Select(a => a.Key).ToList())
            || Differs([.. run.Failed.Select(f => f.ModName)], previous?.Failed.Select(f => f.ModName).ToList());

        if (!changed) return;

        var parts = new List<string>();

        Count(parts, Strings.KeepUp_Installed, run.Installed.Count);
        Count(parts, Strings.KeepUp_Updated, run.Updated.Count);
        Count(parts, Strings.KeepUp_TurnedOff, run.TurnedOff.Count);
        Count(parts, Strings.KeepUp_Dropped, run.Dropped.Count);
        Count(parts, Strings.KeepUp_WaitingForSpt, run.WaitingForSpt.Count);
        Count(parts, Strings.KeepUp_NeedsYouCount, run.Asks.Count);
        Count(parts, Strings.KeepUp_Skipped, run.Failed.Count);
        Count(parts, Strings.KeepUp_ConfigsUpdated, run.ConfigsUpdated.Count);

        if (parts.Count == 0) return;

        UpdateToasts.ShowMessage(
            "keepup",
            Strings.KeepUp_ToastTitle,
            string.Join(Strings.Common_ListSeparator, parts) + ". " + Strings.KeepUp_ToastMore);
    }

    private static bool Differs(IReadOnlyList<string> now, IReadOnlyList<string>? before) =>
        !now.Order(StringComparer.OrdinalIgnoreCase).SequenceEqual(
            (before ?? []).Order(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);

    private static void Count(List<string> parts, string format, int count)
    {
        if (count > 0) parts.Add(LocalizationService.Text(format, count));
    }

    private static void Add(List<string> lines, string format, IReadOnlyList<string> names)
    {
        if (names.Count > 0) lines.Add(LocalizationService.Text(format, Names(names)));
    }

    private static string Names(IReadOnlyList<string> names) =>
        string.Join(Strings.Common_ListSeparator, names.Order(StringComparer.OrdinalIgnoreCase));

    private static void Log(ServerAutoUpdateRun run)
    {
        var quiet = run.Finished && !run.ChangedAnything && run.WaitingForSpt.Count + run.Asks.Count + run.Failed.Count == 0;
        AppLog.Write(quiet ? LogLevel.Debug : LogLevel.Info, "ServerMap",
            $"keep up: \"{run.ListName}\" revision {run.Revision} {(run.Finished ? "done" : $"not finished ({run.Stopped})")} - "
            + $"installed {run.Installed.Count}, updated {run.Updated.Count}, turned off {run.TurnedOff.Count}, "
            + $"turned off as gone from the list {run.Dropped.Count}, "
            + $"turned off once SPT closes {run.WaitingForSpt.Count}, left disabled {run.LeftDisabled.Count}, "
            + $"waiting for an answer {run.Asks.Count}, failed {run.Failed.Count}");
    }
}
