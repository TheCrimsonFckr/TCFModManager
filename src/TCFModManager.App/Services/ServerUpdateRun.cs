using CommunityToolkit.Mvvm.ComponentModel;
using TCFModManager.App.Localization;
using TCFModManager.App.Views;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;

namespace TCFModManager.App.Services;

public enum ServerRunStep
{
    None,
    WaitingForDownloads,
    WaitingForRaid,
    CantTellRaids,
    Stopping,
    Installing,
    Starting,
}

//
// OPEN-87 Part A: stop the server, install what waits for it, start it again. One run at a time, for
// one install: it waits for that install's downloads (A-Q4), and when started by the Options setting
// for no raid on the server (A-Q2), then stops a shared headless (OPEN-81 Q7 path) and the server,
// holds them down while the queue installs (and anything queued meanwhile, or a mod list being
// applied, A-Q6), and starts the server again the Play page's way (A-Q5) whatever happened.
// The game is never closed (A-Q3).
//
public sealed partial class ServerUpdateRun : ObservableObject
{
    private static readonly TimeSpan RaidCheckEvery = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Poll = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan HoldGameCloser = TimeSpan.FromMinutes(30);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActive))]
    private ServerRunStep _step;

    // What the last run came to, for the bar and the Downloads page; cleared when the next one starts.
    [ObservableProperty]
    private string? _note;

    public string? InstallPath { get; private set; }

    public bool IsActive => Step != ServerRunStep.None;

    private bool _automatic;
    private bool _goNow;
    private int _listHolds;
    private CancellationTokenSource _wake = new();

    public bool IsFor(string? installPath) =>
        IsActive && string.Equals(InstallPath, installPath, StringComparison.OrdinalIgnoreCase);

    // Whether the button would do anything for this install now.
    public bool CanGo(string? installPath) =>
        Step == ServerRunStep.None
        || (IsFor(installPath) && (Step is ServerRunStep.WaitingForRaid or ServerRunStep.CantTellRaids
            || (Step == ServerRunStep.WaitingForDownloads && _automatic)));

    partial void OnStepChanged(ServerRunStep value) => AppServices.DownloadQueue.ServerRunChanged();

    partial void OnNoteChanged(string? value) => AppServices.DownloadQueue.ServerRunChanged();

    // The button on the Downloads bar and the waiting cards (A-Q1): asked once, with the raid warning.
    public async Task GoAsync(string installPath)
    {
        if (!CanGo(installPath)) return;

        if (await GameRunsAsync(installPath))
        {
            TellGameRuns();
            return;
        }

        if (!Ask(Strings.ServerRun_AskLead, Strings.ServerRun_AskButton)) return;

        AppLog.Info("Install", "stop, install and start again: asked for");
        Go(installPath, now: false);
    }

    // The queue, whenever an install starts waiting on the server: the Options setting (A-Q1).
    public void ItemWaiting(string installPath, IReadOnlyList<string> running)
    {
        if (Step != ServerRunStep.None || !running.Any(IsServer)) return;
        if (new SettingsService().Load().WhenServerRunning != ServerRunningOnUpdate.StopInstallStart) return;

        AppLog.Info("Install", "stop, install and start again: starting by itself, as Options say");
        _ = RunAsync(installPath, automatic: true);
    }

    // Options, when the setting is changed: a queue already waiting goes now.
    public void SettingChanged(ServerRunningOnUpdate value)
    {
        if (value == ServerRunningOnUpdate.StopInstallStart)
        {
            if (Step == ServerRunStep.None && AppServices.DownloadQueue.FirstWaitingOnServer() is { } waiting)
                ItemWaiting(waiting.InstallPath, waiting.WaitingFor);
            return;
        }

        if (_automatic && Step is ServerRunStep.WaitingForDownloads or ServerRunStep.WaitingForRaid or ServerRunStep.CantTellRaids)
            Wake();
    }

    public static bool AskForList() => Ask(Strings.ServerRun_ListAskLead, Strings.ServerRun_ListAskButton);

    //
    // A-Q6: a mod list's apply, once asked. True once the server is down for it; ReleaseList lets the
    // run start it again once the list's downloads have installed.
    //
    public async Task<bool> HoldForListAsync(string installPath)
    {
        if (IsActive && !IsFor(installPath)) return false;

        _listHolds++;
        if (Step != ServerRunStep.Installing)
        {
            if (Step == ServerRunStep.None && await GameRunsAsync(installPath))
            {
                _listHolds--;
                TellGameRuns();
                return false;
            }

            Go(installPath, now: true);
        }

        while (Step is not (ServerRunStep.Installing or ServerRunStep.None or ServerRunStep.Starting))
            await Task.Delay(200);

        if (Step == ServerRunStep.Installing) return true;

        _listHolds = Math.Max(0, _listHolds - 1);
        return false;
    }

    public void ReleaseList() => _listHolds = Math.Max(0, _listHolds - 1);

    private void Go(string installPath, bool now)
    {
        _automatic = false;
        if (now) _goNow = true;

        if (Step == ServerRunStep.None) _ = RunAsync(installPath, automatic: false);
        else Wake();
    }

    private void Wake()
    {
        var old = _wake;
        _wake = new CancellationTokenSource();
        old.Cancel();
        old.Dispose();
    }

    private async Task PauseAsync(TimeSpan time)
    {
        try
        {
            await Task.Delay(time, _wake.Token);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task RunAsync(string installPath, bool automatic)
    {
        InstallPath = installPath;
        _automatic = automatic;
        Note = null;

        var queue = AppServices.DownloadQueue;
        StopOutcome? stop = null;

        try
        {
            while (!_goNow && queue.HasDownloadsFor(installPath))
            {
                Step = ServerRunStep.WaitingForDownloads;
                await PauseAsync(Poll);
            }

            var lastRaid = (RaidState?)null;
            while (_automatic && !_goNow)
            {
                if (!StillWanted(installPath)) return;

                if (await GameRunsAsync(installPath))
                {
                    AppLog.Info("Install", "stop, install and start again: the game is running; the installs wait for SPT to close");
                    return;
                }

                var (raid, unanswered) = await RaidStateAsync(installPath);
                if (raid == RaidState.None) break;

                if (raid != lastRaid)
                {
                    AppLog.Info("Install", raid == RaidState.Running
                        ? "stop, install and start again: a raid is running; checking again every minute"
                        : $"stop, install and start again: the server can't say whether a raid is running ({unanswered}); waiting, and asking again every minute");
                    lastRaid = raid;
                }

                Step = raid == RaidState.Running ? ServerRunStep.WaitingForRaid : ServerRunStep.CantTellRaids;
                await PauseAsync(RaidCheckEvery);
            }

            if (_automatic && !StillWanted(installPath)) return;

            Step = ServerRunStep.Stopping;

            if (await GameRunsAsync(installPath))
            {
                AppLog.Info("Install", "stop, install and start again: the game is running; not stopping the server");
                Note = Strings.ServerRun_GameRunning;
                return;
            }

            GameCloser.HoldOff(HoldGameCloser);
            stop = await StopAsync(installPath);

            if (stop.Failed is { } failed)
            {
                Note = Text(Strings.ServerRun_StopFailedFormat, SptLaunchProblems.DescribeStop(failed));
                return;
            }

            Step = ServerRunStep.Installing;
            queue.ServerStopped(installPath);

            var quiet = 0;
            while (quiet < 3)
            {
                await Task.Delay(Poll);
                quiet = _listHolds > 0 || queue.IsBusyFor(installPath) ? 0 : quiet + 1;
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Install", "stop, install and start again went wrong", ex);
        }
        finally
        {
            if (stop is { Failed: null })
            {
                Step = ServerRunStep.Starting;
                Note = await StartAgainAsync(installPath, stop);
            }

            GameCloser.EndHold();
            _goNow = false;
            _automatic = false;
            _listHolds = 0;
            Step = ServerRunStep.None;
            InstallPath = null;
            queue.ServerRunEnded();
        }
    }

    private bool StillWanted(string installPath)
    {
        if (new SettingsService().Load().WhenServerRunning != ServerRunningOnUpdate.StopInstallStart)
        {
            AppLog.Info("Install", "stop, install and start again: Options say wait now; left waiting");
            return false;
        }

        if (AppServices.DownloadQueue.WaitsOnServer(installPath)) return true;

        AppLog.Info("Install", "stop, install and start again: nothing waits on the server any more");
        return false;
    }

    private sealed record StopOutcome(bool ServerWasUp, bool StartedHere, bool HeadlessWasUp, SptLaunchResult? Failed);

    private static Task<StopOutcome> StopAsync(string installPath)
    {
        var settings = new SettingsService().Load();

        return Task.Run(() =>
        {
            var server = SptLaunchService.Describe(installPath, SptLaunchTarget.Server);
            var startedHere = SptLaunchService.WasStartedHere(installPath, SptLaunchTarget.Server);

            var headlessWasUp = false;
            if (GameCloser.SparesWindowless(settings, installPath))
            {
                var manager = SptLaunchService.Describe(installPath, SptLaunchTarget.Headless, settings.HeadlessLauncherPath);
                if (manager.IsRunning)
                {
                    var managerStop = SptLaunchService.Stop(installPath, SptLaunchTarget.Headless, settings.HeadlessLauncherPath);
                    AppLog.Info("Install", $"stop, install and start again: {managerStop.Info.ProcessName} {(managerStop.Problem == SptLaunchProblem.None ? "closed" : $"not closed ({managerStop.Problem})")}");
                }

                var games = SptLaunchService.CloseHeadlessGames(installPath);
                if (games > 0) AppLog.Info("Install", $"stop, install and start again: closed {games} headless game(s)");
                headlessWasUp = manager.IsRunning || games > 0;
            }

            if (!server.IsRunning)
            {
                AppLog.Info("Install", "stop, install and start again: the server isn't running");
                return new StopOutcome(false, startedHere, headlessWasUp, null);
            }

            AppLog.Info("Install", $"stop, install and start again: stopping the server ({(startedHere ? "started here" : "not started here")})");
            var result = SptLaunchService.Stop(installPath, SptLaunchTarget.Server);
            if (result.Problem is SptLaunchProblem.None or SptLaunchProblem.NotRunning)
                return new StopOutcome(true, startedHere, headlessWasUp, null);

            AppLog.Warn("Install", $"stop, install and start again: the server could not be stopped: {result.Problem}{(result.Error is null ? "" : " - " + result.Error.Message)}");
            return new StopOutcome(true, startedHere, headlessWasUp, result);
        });
    }

    private static async Task<string?> StartAgainAsync(string installPath, StopOutcome stop)
    {
        var settings = new SettingsService().Load();
        string? note = null;
        var up = false;

        if (stop.ServerWasUp)
        {
            AppLog.Info("Install", "stop, install and start again: starting the server");

            if (string.Equals(installPath, AppServices.SptEnvironment.InstallPath, StringComparison.OrdinalIgnoreCase))
            {
                var again = await AppServices.Play.StartServerAgainAsync();
                up = again.Up;
                note = !again.Started ? Text(Strings.ServerRun_StartFailedFormat, again.Problem)
                    : !again.Up ? Text(Strings.ServerRun_NotUpFormat, Strings.Nav_Server)
                    : stop.StartedHere ? Strings.ServerRun_StartedAgain
                    : Text(Strings.ServerRun_StartedPlayWayFormat, Strings.Nav_Server);
            }
            else
            {
                var result = await Task.Run(() => SptLaunchService.Launch(installPath, SptLaunchTarget.Server, settings.HeadlessLauncherPath, settings.HideServerWindow));
                up = result.Started;
                note = result.Started ? Strings.ServerRun_StartedAgain : Text(Strings.ServerRun_StartFailedFormat, SptLaunchProblems.Describe(result));
            }

            AppLog.Info("Install", $"stop, install and start again: the server {(up ? "is up" : "didn't come up")}");
        }

        if (stop.HeadlessWasUp && (up || !stop.ServerWasUp))
        {
            var headless = await Task.Run(() => SptLaunchService.Launch(installPath, SptLaunchTarget.Headless, settings.HeadlessLauncherPath));
            AppLog.Info("Install", headless.Started || headless.Problem == SptLaunchProblem.AlreadyRunning
                ? "stop, install and start again: started the headless again"
                : $"stop, install and start again: couldn't start the headless again ({headless.Problem})");

            if (!headless.Started && headless.Problem != SptLaunchProblem.AlreadyRunning)
                note = note is null ? Strings.ServerRun_HeadlessNotStarted : note + " " + Strings.ServerRun_HeadlessNotStarted;
        }

        return note;
    }

    private static Task<bool> GameRunsAsync(string installPath)
    {
        var settings = new SettingsService().Load();
        return Task.Run(() => SptLaunchService.IsGameRunning(installPath, GameCloser.SparesWindowless(settings, installPath)));
    }

    private static async Task<RaidAnswer> RaidStateAsync(string installPath)
    {
        var exe = await Task.Run(() => SptLaunchService.Describe(installPath, SptLaunchTarget.Server).ExePath);
        using var api = new SptLauncherApi(SptDirectLaunch.ServerAddress(exe));
        return await FikaRaids.AskAsync(api);
    }

    private static bool IsServer(string executable) =>
        !executable.StartsWith("EscapeFromTarkov", StringComparison.OrdinalIgnoreCase) && !NativeServer.Is(executable);

    private static bool Ask(string lead, string button) =>
        AskWindow.Show(new AskRequest
        {
            Title = Strings.ServerRun_AskTitle,
            Lead = lead,
            Warning = Strings.Play_StopServerWarning,
            First = button,
            Default = AskChoice.Cancel,
            Danger = AskChoice.First,
        }) == AskChoice.First;

    private static void TellGameRuns() =>
        AskWindow.Show(new AskRequest
        {
            Title = Strings.SptInUse_GameTitle,
            Lead = Strings.ServerRun_GameRunning,
            First = Strings.Common_Close,
            Cancel = null,
        });

    private static string Text(string format, params object?[] values) => LocalizationService.Text(format, values);
}
