using System.ComponentModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TCFModManager.App.Localization;
using TCFModManager.App.Services;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;

namespace TCFModManager.App.ViewModels;

//
// The Profile and Server pages, one instance shared by both (AppServices.Play): start this install's
// server, its launcher, and - on a headless setup - its Fika headless launcher, and say which of them
// is already up.
//
// The server and the headless can also be RESTARTED, one at a time and never as a side effect of
// each other, and the server can be STOPPED. The server can run without its window (Options), with
// its own log shown under its card, and the launcher can follow it once it is listening.
//
public partial class PlayViewModel : LocalizedViewModel
{
    private static string Text(string format, params object?[] values) =>
        LocalizationService.Text(format, values);

    //
    // All three targets are started outside this app, so there is nothing to await and no event to
    // subscribe to - a poll is the only way the buttons can tell that the server came up, or that
    // the game was closed from somewhere else. Runs only while the page is on screen.
    //
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(2) };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ServerState))]
    [NotifyPropertyChangedFor(nameof(StartServerLabel))]
    [NotifyPropertyChangedFor(nameof(IsServerRunning))]
    [NotifyPropertyChangedFor(nameof(ServerPath))]
    [NotifyPropertyChangedFor(nameof(CanStartServer))]
    [NotifyPropertyChangedFor(nameof(CanRestartServer))]
    [NotifyPropertyChangedFor(nameof(CanStopServer))]
    [NotifyCanExecuteChangedFor(nameof(AskRestartServerCommand))]
    [NotifyCanExecuteChangedFor(nameof(AskStopServerCommand))]
    private SptLaunchTargetInfo? _server;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ClientState))]
    [NotifyPropertyChangedFor(nameof(ClientPath))]
    [NotifyPropertyChangedFor(nameof(CanStartClient))]
    private SptLaunchTargetInfo? _client;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeadlessState))]
    [NotifyPropertyChangedFor(nameof(HeadlessPath))]
    [NotifyPropertyChangedFor(nameof(CanStartHeadless))]
    [NotifyPropertyChangedFor(nameof(CanRestartHeadless))]
    [NotifyPropertyChangedFor(nameof(HasHeadless))]
    [NotifyCanExecuteChangedFor(nameof(AskRestartHeadlessCommand))]
    private SptLaunchTargetInfo? _headless;

    //
    // A target that went down on its own takes the question about stopping or restarting it with it:
    // left up, Confirm would only answer that there is nothing to stop.
    //
    partial void OnServerChanged(SptLaunchTargetInfo? value)
    {
        OnPropertyChanged(nameof(CanPlay));
        PlayCommand.NotifyCanExecuteChanged();

        if (value is { IsRunning: true, IsNative: false }) return;

        ConfirmingServerStop = false;
        if (ConfirmingRestart == SptLaunchTarget.Server) ConfirmingRestart = null;
    }

    partial void OnHeadlessChanged(SptLaunchTargetInfo? value)
    {
        if (value?.IsRunning != true && ConfirmingRestart == SptLaunchTarget.Headless) ConfirmingRestart = null;
    }

    // The result of the last button press, cleared the next time one is pressed.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    private string _message = "";

    // Named to match the shared ErrorText style in App.xaml, which binds to it.
    [ObservableProperty]
    private bool _hasError;

    //
    // The server's own log, shown under its card while opened there - see ServerLogs. Read on the
    // poll only while it is open.
    //
    [ObservableProperty]
    private bool _showServerLog;

    // The log's last lines, drawn console-style by Behaviors/ConsoleLog (which keeps the reader's
    // place when they have scrolled up).
    [ObservableProperty]
    private IReadOnlyList<string> _serverLogLines = [];

    [ObservableProperty]
    private string? _serverLogPath;

    partial void OnShowServerLogChanged(bool value)
    {
        if (value) UpdateServerLog(AppServices.SptEnvironment.InstallPath);
    }

    private void UpdateServerLog(string? installPath)
    {
        var file = ServerLogs.Newest(installPath);
        ServerLogPath = file;
        ServerLogLines = file is null ? [Strings.Play_ServerLogNone] : ServerLogs.Tail(file);
    }

    [RelayCommand]
    private void OpenServerLogFolder()
    {
        if (ServerLogs.Folder(AppServices.SptEnvironment.InstallPath) is not { } folder) return;

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLog.Warn("Launch", $"couldn't open {folder}: {ex.Message}");
        }
    }

    // Whether Start server runs it without its window (Options) - the card says which it does.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ServerDescription))]
    private bool _hidesServerWindow;

    public string ServerDescription => HidesServerWindow ? Strings.Play_ServerDescriptionHidden : Strings.Play_ServerDescription;

    [ObservableProperty]
    private bool _startHeadlessWithServer;

    partial void OnStartHeadlessWithServerChanged(bool value)
    {
        var settings = new SettingsService().Load();
        if (settings.StartHeadlessWithServer == value) return;

        settings.StartHeadlessWithServer = value;
        new SettingsService().Save(settings);
        AppLog.Info("Play", $"start the headless with the server: {(value ? "on" : "off")}");
    }

    // Set while the page waits for the server to open its port.
    [ObservableProperty]
    private bool _isWaitingForServer;

    // The wait for the server, called off by Stop server or a restart.
    private CancellationTokenSource? _launcherWait;

    // The server's ports that nothing held before it was started - only those can say it is up.
    private IReadOnlySet<int>? _portsBeforeStart;

    //
    // "N conflicts - see Dependencies and Conflicts" (OPEN-11 R4), or null when there are none.
    // A warning only: launching is never held up by it.
    //
    [ObservableProperty]
    private string? _conflictWarning;

    //
    // OPEN-23 R4: a server mod's dependency missed or missing - SPT then loads no server mods at all.
    // Null when nothing does. A warning only, like the conflicts above.
    //
    [ObservableProperty]
    private string? _installWideWarning;

    // OPEN-13 R4: "3 mods aren't for SPT 4.1.6" - a note before launching, never a gate.
    [ObservableProperty]
    private string? _notForSptWarning;

    // OPEN-95 item 6: enabled server mods SPT refuses, so it loads no server mod at all.
    [ObservableProperty]
    private string? _refusedBySptWarning;

    // OPEN-52 N28: enabled mods whose own files name a mod they need that isn't installed or is off.
    [ObservableProperty]
    private string? _missingNeedsWarning;

    [RelayCommand]
    private static void ShowNotForSpt() => AppNavigation.ShowInstalledNotForSpt();

    // Rechecked whenever the page opens - the install alone, no network.
    public async Task RefreshConflictsAsync()
    {
        var installPath = AppServices.SptEnvironment.InstallPath;
        if (string.IsNullOrWhiteSpace(installPath))
        {
            ConflictWarning = null;
            InstallWideWarning = null;
            NotForSptWarning = null;
            RefusedBySptWarning = null;
            MissingNeedsWarning = null;
            return;
        }

        try
        {
            var (cards, conflicts) = await ModConflicts.ScanAsync(installPath);
            ConflictWarning = conflicts.Count == 0 ? null : Strings.Installed_ConflictCount(conflicts.Count, conflicts.Count);
            InstallWideWarning = DependencyVersions.InstallWideText(
                DependencyVersions.Solve(cards, AppServices.SptEnvironment.InstalledVersion), forPlayPage: true);

            var refused = cards.Count(c => c.RefusedBySpt);
            RefusedBySptWarning = refused == 0 ? null
                : Strings.Installed_RefusedBySptCount(refused, refused, AppServices.SptEnvironment.InstalledVersion);

            var notForSpt = cards.Count(c => !c.IsDisabled && c.IsSptWarningShown);
            NotForSptWarning = notForSpt == 0 ? null
                : Strings.Installed_NotForSptCount(notForSpt, notForSpt, AppServices.SptEnvironment.InstalledVersion);

            var needing = await Task.Run(() =>
            {
                var entries = cards.SelectMany(c => c.Entries).ToList();
                var graph = ModDependencyGraph.Build(entries, AppServices.ListedDependencies.For(entries));
                var loaded = InstalledModScanner.LoadedPluginGuids(installPath);
                return cards.Where(c => !c.IsDisabled && graph.MissingFor(c.Entries, loaded).Count > 0).ToList();
            });
            if (needing.Count > 0)
                AppLog.Info("Play", $"mods needing something missing or off: {string.Join(", ", needing.Select(c => c.Name))}");
            MissingNeedsWarning = needing.Count == 0 ? null : Strings.Play_MissingNeeds(needing.Count, needing.Count);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            ConflictWarning = null;
            InstallWideWarning = null;
            NotForSptWarning = null;
            RefusedBySptWarning = null;
            MissingNeedsWarning = null;
        }
    }

    [RelayCommand]
    private static void ShowConflicts() => AppNavigation.Navigate(typeof(Views.DependenciesPage));

    public PlayViewModel()
    {
        _poll.Tick += async (_, _) => await PollAsync();

        // The folder is set on the Options page, and this page has to notice when it changes
        // rather than showing what it found the first time it was opened.
        AppServices.SptEnvironment.PropertyChanged += OnEnvironmentChanged;
        WatchSearch();

        Refresh();
    }

    public bool HasMessage => !string.IsNullOrEmpty(Message);

    // Only what stops the server being started; running or not is said by the Start server button.
    public string ServerState => Server is { Problem: SptLaunchProblem.NoInstallFolder or SptLaunchProblem.ExeNotFound } or { IsNative: true }
        ? SptLaunchProblems.DescribeState(Server)
        : "";

    public bool IsServerRunning => Server?.IsRunning == true;

    public string StartServerLabel => IsServerRunning ? Strings.Play_ServerRunning : Strings.Play_StartServer;

    public string ClientState => Client is null ? "" : SptLaunchProblems.DescribeState(Client);

    public string HeadlessState => Headless is null ? "" : SptLaunchProblems.DescribeState(Headless);

    public string? ServerPath => string.IsNullOrEmpty(Server?.ExePath) ? null : Server.ExePath;

    public string ClientPath => Client?.ExePath ?? "";

    public string HeadlessPath => Headless?.ExePath ?? "";

    public bool CanStartServer => Server?.CanLaunch == true && !IsSearching && !IsWaitingForKeepUp;

    public bool CanStartClient => Client?.CanLaunch == true && !IsWaitingForKeepUp;

    public bool CanStartHeadless => Headless?.CanLaunch == true && !IsWaitingForKeepUp;

    //
    // Only while it is actually up. A restart is not a second start - offering it on something that
    // is down invites a press that quietly starts a server nobody asked for.
    //
    public bool CanRestartServer => Server is { IsRunning: true, IsNative: false } && !IsBusy;

    public bool CanRestartHeadless => Headless?.IsRunning == true && !IsBusy;

    public bool CanStopServer => Server is { IsRunning: true, IsNative: false } && !IsBusy;

    //
    // Which target the page is asking about before it kills anything, or null when it is not asking.
    //
    // The confirmation is on the card rather than in a dialog: the warning is about the thing the
    // card is describing, and a modal over a page with three buttons on it is heavier than the
    // decision. Asking at all is not optional - a running server may have somebody in a raid on it,
    // and that is not recoverable by pressing the other button.
    //
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConfirmingServerRestart))]
    [NotifyPropertyChangedFor(nameof(ConfirmingHeadlessRestart))]
    private SptLaunchTarget? _confirmingRestart;

    // Asked on the card the same way as a restart, and for the same reason.
    [ObservableProperty]
    private bool _confirmingServerStop;

    // A stop or a restart is under way.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRestartServer))]
    [NotifyPropertyChangedFor(nameof(CanRestartHeadless))]
    [NotifyPropertyChangedFor(nameof(CanStopServer))]
    [NotifyCanExecuteChangedFor(nameof(AskRestartServerCommand))]
    [NotifyCanExecuteChangedFor(nameof(AskRestartHeadlessCommand))]
    [NotifyCanExecuteChangedFor(nameof(AskStopServerCommand))]
    private bool _isBusy;

    public bool ConfirmingServerRestart => ConfirmingRestart == SptLaunchTarget.Server;

    public bool ConfirmingHeadlessRestart => ConfirmingRestart == SptLaunchTarget.Headless;

    //
    // Whether the headless card belongs on this page.
    //
    // The launcher on disk is the usual answer - only a setup running a headless client has one, so
    // on every other install the card stays off the page rather than showing a dead button for
    // something that was never installed. The setting is the second way in, for a machine that
    // starts its headless some other way: it has told the app what it is, and hiding the card would
    // contradict that.
    //
    public bool HasHeadless => Headless?.Exists == true || RunsHeadlessClient;

    // What Options has been told this machine is - see AppSettings.PlaysHere / RunsHeadlessClient.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHeadless))]
    [NotifyPropertyChangedFor(nameof(RoleSummary))]
    [NotifyPropertyChangedFor(nameof(NeedsRoleAnswer))]
    private bool _runsHeadlessClient;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RoleSummary))]
    private bool _playsHere = true;

    //
    // Shown on the card because it is the thing that decides what a served mod list brings to this
    // machine, and the Play page is where somebody stands when that matters.
    //
    public string RoleSummary => (PlaysHere, RunsHeadlessClient) switch
    {
        (false, true) => Strings.Play_RoleHeadless,
        (true, true) => Strings.Play_RolePlaysAndHosts,
        _ => "",
    };

    //
    // A launcher is here but nobody has said what the machine is, so a served list is being filtered
    // as though this were an ordinary player - which is the safe reading, and probably not the right
    // one on a box with a headless launcher in it.
    //
    // The prompt for this fires when the install folder is set, which someone who set theirs months
    // ago will never do again. This is how they find out there is a question to answer.
    //
    public bool NeedsRoleAnswer => Headless?.Exists == true && !RunsHeadlessClient;

    private int _pollUsers;
    private int _profileUsers;
    private bool _windowAway;
    private bool _pollHeld;

    // Called by each page that shows this, so the poll only runs while one of them is on screen.
    public void StartPolling(bool showsProfiles = false)
    {
        if (showsProfiles && _profileUsers++ == 0) ForgetProfileReads();
        Refresh();
        if (_pollUsers++ == 0 && !_windowAway && !_pollHeld) _poll.Start();
        _ = RefreshToolsAsync();
    }

    public void StopPolling(bool showsProfiles = false)
    {
        if (showsProfiles && _profileUsers > 0) _profileUsers--;
        if (_pollUsers > 0 && --_pollUsers == 0) _poll.Stop();
    }

    // The main window minimised or hidden to the tray.
    public void SetWindowAway(bool away)
    {
        if (away == _windowAway) return;
        _windowAway = away;

        if (away)
        {
            _poll.Stop();
            return;
        }

        ForgetProfileReads();
        if (_pollUsers == 0) return;

        Refresh();
        if (!_pollHeld) _poll.Start();
    }

    private void HoldPolling()
    {
        _pollHeld = true;
        _poll.Stop();
    }

    private void ResumePolling()
    {
        _pollHeld = false;
        if (_pollUsers > 0 && !_windowAway) _poll.Start();
    }

    private static readonly StepTotals PollTimes = new("Play", "PagePoll", TimeSpan.FromMinutes(1));

    // What the polls look up about the server, launcher, headless and game - process look-ups and
    // file checks, so the timer ticks gather them off the UI thread (OPEN-88 P1).
    private sealed record ProcessReadings(
        SptLaunchTargetInfo Server, SptLaunchTargetInfo Client, SptLaunchTargetInfo? Headless, bool GameRunning);

    private static ProcessReadings ReadProcesses(string? installPath, AppSettings settings, bool withHeadless)
    {
        var spares = GameCloser.SparesWindowless(settings, installPath);
        return new ProcessReadings(
            SptLaunchService.Describe(installPath, SptLaunchTarget.Server),
            SptLaunchService.Describe(installPath, SptLaunchTarget.Client, sparesWindowless: spares),
            withHeadless ? SptLaunchService.Describe(installPath, SptLaunchTarget.Headless, settings.HeadlessLauncherPath) : null,
            SptLaunchService.IsGameRunning(installPath, spares));
    }

    private bool _polling;

    private async Task PollAsync()
    {
        if (_polling) return;
        _polling = true;
        try
        {
            var timer = new StepTimer();
            var installPath = AppServices.SptEnvironment.InstallPath;
            var settings = new SettingsService().Snapshot();
            var readings = await Task.Run(() => ReadProcesses(installPath, settings, withHeadless: true));
            timer.Lap("background");

            if (!string.Equals(installPath, AppServices.SptEnvironment.InstallPath, StringComparison.OrdinalIgnoreCase)) return;
            ApplyPoll(installPath, settings, readings, timer);
        }
        finally
        {
            _polling = false;
        }
    }

    [RelayCommand]
    private void Refresh()
    {
        var timer = new StepTimer();
        var installPath = AppServices.SptEnvironment.InstallPath;

        // Read again whenever settings.json has changed, because Options can change either of these
        // while this page is open and the poll is already running.
        var settings = new SettingsService().Snapshot();
        var readings = ReadProcesses(installPath, settings, withHeadless: true);
        timer.Lap("processes");

        ApplyPoll(installPath, settings, readings, timer);
    }

    private void ApplyPoll(string? installPath, AppSettings settings, ProcessReadings readings, StepTimer timer)
    {
        Server = readings.Server;
        Client = readings.Client;
        Headless = readings.Headless!;
        timer.Lap("targets");

        var roles = settings.Roles;
        PlaysHere = roles.HasFlag(InstallRoles.Player);
        RunsHeadlessClient = roles.HasFlag(InstallRoles.Headless);

        HidesServerWindow = settings.HideServerWindow;
        StartHeadlessWithServer = settings.StartHeadlessWithServer;

        if (ShowServerLog) UpdateServerLog(installPath);
        timer.Lap("serverLog");

        RefreshGame(settings, readings.GameRunning);
        timer.Lap("game");
        RefreshServerStop();
        RefreshDirect(installPath, settings);
        timer.Lap("profiles");
        RefreshStats(installPath);
        timer.Lap("stats");
        UpdateToolStates();
        timer.Lap("tools");
        PollTimes.Add(timer);
    }

    [RelayCommand]
    private async Task StartServerAsync()
    {
        var settings = new SettingsService().Load();

        // Not when the Play card starts the game itself - the SPT launcher is what that replaces.
        var openLauncher = settings.StartLauncherAfterServer && !IsDirectLaunchOn && Client is { CanLaunch: true };

        if (!await WaitForKeepUpAsync(m => Message = m)) return;
        await StartServerAndWaitAsync(settings, openLauncher);
    }

    private async Task StartServerAndWaitAsync(AppSettings settings, bool openLauncher)
    {
        OfferBrokenModSearch = false;
        if (RefusedWhileSearching()) return;

        var ports = SptServerReadiness.PortsFor(Server?.ExePath);
        _portsBeforeStart = ports.Where(p => !SptServerReadiness.IsListening(new HashSet<int> { p })).ToHashSet();

        Start(SptLaunchTarget.Server, settings.HideServerWindow);

        if (HasError) return;

        // With no window, the log below is where the server says what it is doing.
        if (settings.HideServerWindow) ShowServerLog = true;

        var withHeadless = settings.StartHeadlessWithServer && Headless is { CanLaunch: true };

        // Watched for without the launcher too when it has no window: otherwise a server that gives
        // up on starting would just be gone, with nothing said.
        if (openLauncher || settings.HideServerWindow || withHeadless || WineHost.IsWine) await WaitForServerAsync(openLauncher, withHeadless);
    }

    //
    // Once the server is listening, the launcher (when asked for). Given three minutes - a heavily
    // modded server can take a while to load - and dropped if the server goes down or the launcher
    // is started some other way meanwhile.
    //
    private async Task WaitForServerAsync(bool openLauncher, bool startHeadless = false)
    {
        IsWaitingForServer = true;
        Message = openLauncher ? Strings.Play_WaitingForServer : Strings.Play_WaitingForServerOnly;

        _launcherWait?.Cancel();
        var cancel = _launcherWait = new CancellationTokenSource();

        try
        {
            var installPath = AppServices.SptEnvironment.InstallPath;
            var spares = GameCloser.SparesWindowless(new SettingsService().Load(), installPath);
            var ports = _portsBeforeStart ?? SptServerReadiness.PortsFor(Server?.ExePath);
            var portList = string.Join(", ", SptServerReadiness.PortsFor(Server?.ExePath).Order());

            if (ports.Count == 0)
            {
                // Everything the server could use was already taken before it started: whatever
                // answers there is not this server, so there is nothing to wait for.
                HasError = true;
                Message = Text(Strings.Play_ServerPortTakenFormat, portList);
                return;
            }

            var started = DateTime.UtcNow;

            // Looked at afresh each second (the page's own poll stops when it is left). The first
            // seconds are given regardless: the new process may not be listed yet.
            bool StillWanted() =>
                !SptLaunchService.LastServerLackedDotnet(installPath)
                && (DateTime.UtcNow - started < TimeSpan.FromSeconds(15)
                    || (SptLaunchService.Describe(installPath, SptLaunchTarget.Server).IsRunning
                        && (!openLauncher || !SptLaunchService.Describe(
                            installPath, SptLaunchTarget.Client, sparesWindowless: spares).IsRunning)));

            bool up;
            try
            {
                up = await SptServerReadiness.WaitUntilListeningAsync(ports, TimeSpan.FromMinutes(3), StillWanted, cancel.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            // Stopped or restarted meanwhile: that says what happened.
            if (cancel.IsCancellationRequested) return;

            Refresh();
            var waitedOn = string.Join(", ", ports.Order());
            if (up)
            {
                new ServerUpLog().Note(installPath!, DateTimeOffset.Now);
                _ = Task.Delay(TimeSpan.FromSeconds(3)).ContinueWith(
                    _ => AppServices.BrokenModFinder.CheckAgainstServer(installPath),
                    TaskScheduler.FromCurrentSynchronizationContext());
            }

            var headlessFailed = false;
            var headlessStarted = false;
            if (up && startHeadless && Headless is { CanLaunch: true })
            {
                Start(SptLaunchTarget.Headless);
                headlessFailed = HasError;
                headlessStarted = !HasError;
            }

            if (up && openLauncher && Client is { CanLaunch: true })
            {
                Start(SptLaunchTarget.Client);
            }
            else if (up && headlessFailed)
            {
                // Start said why the headless didn't start.
            }
            else if (up)
            {
                HasError = false;
                Message = headlessStarted ? Strings.Play_ServerUpHeadlessStarted : Strings.Play_ServerIsUp;
            }
            else if (Server?.IsRunning != true && SptLaunchService.LastServerLackedDotnet(installPath))
            {
                HasError = true;
                Message = SptLaunchProblems.DescribeDotnetMissing(installPath);
                ShowServerLog = false;
            }
            else if (Server?.IsRunning != true)
            {
                // It went before it was up - on startup SPT gives up on a taken port or a mod that
                // fails its checks, and says why in its log (the only place, when it has no window).
                HasError = true;
                Message = openLauncher ? Strings.Play_ServerStoppedStarting : Strings.Play_ServerStoppedStartingOnly;
                ShowServerLog = true;
                OfferBrokenModSearch = true;
            }
            else if (openLauncher && Client?.IsRunning != true)
            {
                HasError = true;
                Message = Text(Strings.Play_ServerNotUpFormat, waitedOn);
            }
            else if (!openLauncher)
            {
                HasError = true;
                Message = Text(Strings.Play_ServerNotUpOnlyFormat, waitedOn);
            }
            else
            {
                // The launcher was opened some other way meanwhile: nothing left to wait for or say.
                Message = "";
            }
        }
        finally
        {
            IsWaitingForServer = false;
            if (ReferenceEquals(_launcherWait, cancel)) _launcherWait = null;
        }
    }

    [RelayCommand]
    private async Task StartClientAsync()
    {
        if (await WaitForKeepUpAsync(m => Message = m)) Start(SptLaunchTarget.Client);
    }

    [RelayCommand]
    private async Task StartHeadlessAsync()
    {
        if (await WaitForKeepUpAsync(m => Message = m)) Start(SptLaunchTarget.Headless);
    }

    private void Start(SptLaunchTarget target, bool hidden = false)
    {
        if (RefusedWhileSearching()) return;

        var installPath = AppServices.SptEnvironment.InstallPath;
        var spares = target == SptLaunchTarget.Client
            && GameCloser.SparesWindowless(new SettingsService().Load(), installPath);

        var result = SptLaunchService.Launch(installPath, target, HeadlessOverride(), hidden, spares);

        HasError = !result.Started;
        Message = result.Started
            ? Text(Strings.Play_StartedFormat, result.Info.ProcessName)
            : SptLaunchProblems.Describe(result);

        Refresh();

        if (result.LackedDotnet is { } lacked) _ = SayLauncherLackedDotnetAsync(lacked, installPath, _isQuickPlay);
    }

    private async Task SayLauncherLackedDotnetAsync(Task<bool> lacked, string? installPath, bool quickPlay)
    {
        if (!await lacked) return;

        Refresh();
        HasError = true;
        Message = SptLaunchProblems.DescribeLauncherDotnetMissing(installPath);
        if (quickPlay) AppNavigation.ShowPlayProblem();
    }

    // Only one question on the page at a time, so asking one withdraws the other.
    [RelayCommand(CanExecute = nameof(CanRestartServer))]
    private void AskRestartServer()
    {
        ConfirmingServerStop = false;
        ConfirmingRestart = SptLaunchTarget.Server;
    }

    [RelayCommand(CanExecute = nameof(CanRestartHeadless))]
    private void AskRestartHeadless()
    {
        ConfirmingServerStop = false;
        ConfirmingRestart = SptLaunchTarget.Headless;
    }

    [RelayCommand(CanExecute = nameof(CanStopServer))]
    private void AskStopServer()
    {
        ConfirmingRestart = null;
        ConfirmingServerStop = true;
    }

    [RelayCommand]
    private void CancelStop() => ConfirmingServerStop = false;

    [RelayCommand]
    private async Task ConfirmStopAsync()
    {
        if (!ConfirmingServerStop) return;

        ConfirmingServerStop = false;
        _launcherWait?.Cancel();
        IsBusy = true;
        HoldPolling();

        try
        {
            var installPath = AppServices.SptEnvironment.InstallPath;

            // With "Close the game when the server stops" ticked, the game goes first, while the
            // server can still answer its quit (see GameCloser) - it then closes in seconds rather
            // than hanging until it is killed.
            var gameClosedFirst = await CloseGameBeforeServerAsync(installPath);

            var result = await Task.Run(() => SptLaunchService.Stop(installPath, SptLaunchTarget.Server));

            var gameFailed = gameClosedFirst is { Problem: not (SptLaunchProblem.None or SptLaunchProblem.NotRunning) };
            HasError = result.Problem != SptLaunchProblem.None || gameFailed;
            Message = result.Problem != SptLaunchProblem.None
                ? SptLaunchProblems.DescribeStop(result)
                : gameClosedFirst?.Problem == SptLaunchProblem.None
                    ? Text(Strings.Play_StoppedAfterGameFormat, result.Info.ProcessName)
                    : gameFailed
                        ? SptLaunchProblems.Describe(gameClosedFirst!) + " " + Text(Strings.Play_StoppedFormat, result.Info.ProcessName)
                        : Text(Strings.Play_StoppedFormat, result.Info.ProcessName);
        }
        finally
        {
            IsBusy = false;
            Refresh();
            ResumePolling();
        }
    }

    [RelayCommand]
    private void CancelRestart() => ConfirmingRestart = null;

    //
    // Off the UI thread: stopping waits on a process to actually go, up to five seconds twice over,
    // and a window that stops redrawing while it happens reads as the app having hung on a button
    // whose whole job is killing something.
    //
    [RelayCommand]
    private async Task ConfirmRestartAsync()
    {
        if (ConfirmingRestart is not { } target) return;

        ConfirmingRestart = null;
        IsBusy = true;

        // A wait for the server before the restart is about a process that is going.
        _launcherWait?.Cancel();
        var watchRestart = false;
        var restartHeadless = false;
        IReadOnlySet<int>? portsAfterRestart = null;

        // The poll would otherwise redraw the card mid-stop and offer a Start for the gap between
        // the process going and the new one appearing.
        HoldPolling();

        try
        {
            var installPath = AppServices.SptEnvironment.InstallPath;
            var headless = HeadlessOverride();
            var settings = new SettingsService().Load();
            var hidden = settings.HideServerWindow;

            // The server being down for a restart is not it stopping (GameCloser).
            if (target == SptLaunchTarget.Server) GameCloser.HoldOff(TimeSpan.FromMinutes(1));

            if (target == SptLaunchTarget.Server && settings.StartHeadlessWithServer && Headless is { IsRunning: true })
            {
                await Task.Run(() => SptLaunchService.Stop(installPath, SptLaunchTarget.Headless));
                restartHeadless = true;
            }

            var result = await Task.Run(() => SptLaunchService.Restart(installPath, target, headless, hidden));

            HasError = !result.Started;
            Message = result.Started
                ? Text(Strings.Play_RestartedFormat, result.Info.ProcessName)
                : SptLaunchProblems.Describe(result);

            watchRestart = result.Started && (hidden || restartHeadless) && target == SptLaunchTarget.Server;
            if (watchRestart)
            {
                portsAfterRestart = SptServerReadiness.PortsFor(Server?.ExePath)
                    .Where(p => !SptServerReadiness.IsListening(new HashSet<int> { p }))
                    .ToHashSet();
            }
        }
        finally
        {
            IsBusy = false;
            GameCloser.EndHold();
            Refresh();
            ResumePolling();
        }

        // With no window, the log is where it says how the restart went, and a start that fails is
        // reported rather than just gone.
        if (watchRestart)
        {
            if (new SettingsService().Load().HideServerWindow) ShowServerLog = true;
            _portsBeforeStart = portsAfterRestart;
            await WaitForServerAsync(openLauncher: false, startHeadless: restartHeadless);
        }
    }

    private static string? HeadlessOverride() => new SettingsService().Load().HeadlessLauncherPath;

    private void OnEnvironmentChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SptEnvironmentViewModel.InstallPath)) Refresh();
    }
}
