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
    public IReadOnlyList<string> WaitingForSpt { get; init; } = [];
    public IReadOnlyList<string> LeftDisabled { get; init; } = [];
    public IReadOnlyList<string> LeftNewer { get; init; } = [];
    public IReadOnlyList<string> NotPublished { get; init; } = [];
    public IReadOnlyList<string> NotForSpt { get; init; } = [];
    public IReadOnlyList<ModListFetchFailure> Failed { get; init; } = [];
    public IReadOnlyList<ServerAutoUpdatePage> Pages { get; init; } = [];

    public bool ChangedAnything => Installed.Count + Updated.Count + TurnedOff.Count > 0;

    public bool IsWaiting => Stopped == ModListStop.InstallInUse || WaitingForSpt.Count > 0;
}

public sealed partial class ServerAutoUpdater : LocalizedViewModel
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(5);

    private readonly SettingsService _settings = new();
    private readonly HashSet<string> _failedThisSession = [];
    private bool _polling;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    [NotifyPropertyChangedFor(nameof(PreLaunchNote))]
    private bool _isRunning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    [NotifyPropertyChangedFor(nameof(PreLaunchNote))]
    [NotifyPropertyChangedFor(nameof(Pages))]
    [NotifyPropertyChangedFor(nameof(HasPages))]
    private ServerAutoUpdateRun? _lastRun;

    public ServerAutoUpdater()
    {
        if (Application.Current?.Dispatcher is { } dispatcher)
            _ = new DispatcherTimer(PollInterval, DispatcherPriority.Background, OnPollTick, dispatcher);
    }

    public string? Summary
    {
        get
        {
            if (IsRunning) return Strings.KeepUp_Running;
            if (LastRun is not { } run) return null;

            var when = run.At.ToString("g", CultureInfo.CurrentCulture);
            var details = new List<string>();

            Add(details, Strings.KeepUp_Installed, run.Installed);
            Add(details, Strings.KeepUp_Updated, run.Updated);
            Add(details, Strings.KeepUp_TurnedOff, run.TurnedOff);
            Add(details, Strings.KeepUp_WaitingForSpt, run.WaitingForSpt);
            Add(details, Strings.KeepUp_LeftDisabled, run.LeftDisabled);
            Add(details, Strings.KeepUp_LeftNewer, run.LeftNewer);
            Add(details, Strings.KeepUp_NotPublished, run.NotPublished);
            Add(details, Strings.KeepUp_NotForSpt, run.NotForSpt);
            Add(details, Strings.KeepUp_Failed, [.. run.Failed.Select(f => $"{f.ModName} ({f.Reason})")]);

            var first = run.Finished && details.Count == 0
                ? LocalizationService.Text(Strings.KeepUp_UpToDateFormat, run.Revision, when)
                : LocalizationService.Text(Strings.KeepUp_SummaryFormat, when, run.Revision);

            details.Insert(0, first);
            return string.Join(Environment.NewLine, details);
        }
    }

    public string? PreLaunchNote =>
        IsRunning ? Strings.KeepUp_PreLaunchRunning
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

    public static bool AppliesHere(ModList list) =>
        list is { Origin: ModListOrigin.Server, IsEditable: false }
        && AppServices.ModLists.GetPublished() is null
        && !ServerMapReporting.HostsServerMap(AppServices.SptEnvironment.InstallPath);

    public void ForgetFailures() => _failedThisSession.Clear();

    public async Task RunAsync(ModList? list)
    {
        if (list is null || IsRunning || !AppliesHere(list)) return;

        var stored = _settings.Load().ServerMap;
        if (!stored.KeepUpWithServer) return;

        var key = KeyFor(list);
        if (string.Equals(stored.KeptUpTo, key, StringComparison.Ordinal) || _failedThisSession.Contains(key)) return;

        if (AppServices.BrokenModFinder.IsActive)
        {
            AppLog.Info("ServerMap", $"keep up: \"{list.Name}\" revision {list.Revision} waits - Find the broken mod is in progress");
            return;
        }

        IsRunning = true;

        try
        {
            var run = await ApplyAsync(list);
            LastRun = run;
            Tell(run);

            if (run.Finished) Remember(key);
            else if (!run.IsWaiting) _failedThisSession.Add(key);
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

    private static void Tell(ServerAutoUpdateRun run)
    {
        var parts = new List<string>();

        Count(parts, Strings.KeepUp_Installed, run.Installed.Count);
        Count(parts, Strings.KeepUp_Updated, run.Updated.Count);
        Count(parts, Strings.KeepUp_TurnedOff, run.TurnedOff.Count);
        Count(parts, Strings.KeepUp_WaitingForSpt, run.WaitingForSpt.Count);
        Count(parts, Strings.KeepUp_Skipped, run.NotPublished.Count + run.NotForSpt.Count + run.Failed.Count);

        if (parts.Count == 0) return;

        UpdateToasts.ShowMessage(
            "keepup",
            Strings.KeepUp_ToastTitle,
            string.Join(Strings.Common_ListSeparator, parts) + ". " + Strings.KeepUp_ToastMore);
    }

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

    private static async Task<ServerAutoUpdateRun> ApplyAsync(ModList list)
    {
        var run = new ServerAutoUpdateRun { At = DateTimeOffset.Now, ListName = list.Name, Revision = list.Revision };

        var preview = await AppServices.ModListWorkflow.PreviewAsync(list);
        if (preview is null)
        {
            AppLog.Warn("ServerMap", $"keep up: \"{list.Name}\" revision {list.Revision} - couldn't read the install");
            return run;
        }

        run = run with
        {
            LeftDisabled = [.. preview.Plan.Enable.Select(a => a.Name)],
            LeftNewer = [.. preview.Plan.Update.Where(a => a.IsDowngrade).Select(a => a.Name)],
        };

        var plan = Unattended(preview.Plan);
        var disables = plan.Disable.Select(a => a.Name).ToList();

        if (disables.Count > 0 && ModInstallService.RunningBlockers(preview.Install.InstallPath).Count > 0)
        {
            run = run with { WaitingForSpt = disables };
            plan = Only(plan, kind => kind != ModListActionKind.Disable);
            disables = [];
        }

        if (plan.IsNoOp)
        {
            run = run with { Finished = run.WaitingForSpt.Count == 0 };
            if (run.Finished) AppServices.ModLists.SetActiveServer(list.Id);
            Log(run);
            return run;
        }

        var notPublished = new List<string>();
        var notForSpt = new List<string>();
        var pages = new List<ServerAutoUpdatePage>();

        var prompts = new ModListPrompts(
            changes =>
            {
                notPublished.AddRange(changes.Select(c => c.Action.Name));
                return [];
            },
            downloads =>
            {
                pages.AddRange(downloads.Select(d => new ServerAutoUpdatePage(d.Target.Name, d.Target.DetailUrl)));
                return true;
            },
            downloads =>
            {
                notForSpt.AddRange(downloads.Select(d => d.Action.Name));
                return IncompatibleAnswer.SkipThese;
            });

        var result = await AppServices.ModListWorkflow.ApplyAsync(preview with { Plan = plan }, prompts);

        var skipped = notPublished.Concat(notForSpt).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var failed = result.Fetched.Failed.Where(f => !skipped.Contains(f.ModName)).ToList();
        var onlySkips = result.Stopped == ModListStop.FetchFailed && failed.Count == 0;
        var stopped = result.Stopped;
        IReadOnlyList<string> turnedOff = result.Completed ? disables : [];

        if (onlySkips && disables.Count > 0)
        {
            var second = await AppServices.ModListWorkflow.ApplyAsync(
                preview with { Plan = Only(plan, kind => kind == ModListActionKind.Disable) },
                ModListPrompts.Reject,
                takeSnapshot: false);

            if (second.Completed) turnedOff = disables;
            else if (second.Stopped == ModListStop.InstallInUse) run = run with { WaitingForSpt = disables };
            else stopped = second.Stopped;
        }
        else if (result.Stopped == ModListStop.InstallInUse && disables.Count > 0)
        {
            run = run with { WaitingForSpt = disables };
        }

        var finished = (result.Completed || onlySkips) && turnedOff.Count == disables.Count && run.WaitingForSpt.Count == 0;

        if (finished && !result.Completed) AppServices.ModLists.SetActiveServer(list.Id);

        run = run with
        {
            Finished = finished,
            Stopped = finished ? null : stopped,
            Installed = [.. result.Fetched.Fetched.Where(a => a.Kind == ModListActionKind.Install).Select(a => a.Name)],
            Updated = [.. result.Fetched.Fetched.Where(a => a.Kind != ModListActionKind.Install).Select(a => a.Name)],
            TurnedOff = turnedOff,
            NotPublished = notPublished,
            NotForSpt = notForSpt,
            Failed = failed,
            Pages = pages,
        };

        Log(run);
        return run;
    }

    private static ModListPlan Unattended(ModListPlan plan) => new()
    {
        ListId = plan.ListId,
        ListName = plan.ListName,
        Policy = plan.Policy,
        Actions =
        [
            .. plan.Actions.Select(a => a.Kind switch
            {
                ModListActionKind.Enable => a with { Kind = ModListActionKind.Keep, NeedsUpdateAfterEnable = false },
                ModListActionKind.Update when a.IsDowngrade => a with { Kind = ModListActionKind.Keep },
                _ => a,
            }),
        ],
    };

    private static ModListPlan Only(ModListPlan plan, Func<ModListActionKind, bool> keeps) => new()
    {
        ListId = plan.ListId,
        ListName = plan.ListName,
        Policy = plan.Policy,
        Actions = [.. plan.Actions.Select(a => keeps(a.Kind) ? a : a with { Kind = ModListActionKind.Keep })],
    };

    private void Remember(string key)
    {
        var settings = _settings.Load();
        settings.ServerMap.KeptUpTo = key;
        _settings.Save(settings);
    }

    private static string KeyFor(ModList list) => $"{list.Id}:{list.Revision}";

    private static void Log(ServerAutoUpdateRun run) =>
        AppLog.Info("ServerMap",
            $"keep up: \"{run.ListName}\" revision {run.Revision} {(run.Finished ? "done" : $"not finished ({run.Stopped})")} - "
            + $"installed {run.Installed.Count}, updated {run.Updated.Count}, turned off {run.TurnedOff.Count}, "
            + $"turned off once SPT closes {run.WaitingForSpt.Count}, left disabled {run.LeftDisabled.Count}, "
            + $"left newer {run.LeftNewer.Count}, version not published {run.NotPublished.Count}, "
            + $"not for this SPT {run.NotForSpt.Count}, failed {run.Failed.Count}");
}
