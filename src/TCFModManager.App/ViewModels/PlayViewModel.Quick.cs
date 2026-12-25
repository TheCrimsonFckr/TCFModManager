using System.ComponentModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;
using TCFModManager.App.Localization;
using TCFModManager.App.Services;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;

namespace TCFModManager.App.ViewModels;

//
// Quick play (OPEN-43): from anywhere, the server and the last used profile. With a usable Play card
// it is PLAY for the picked profile; without one, the server and then the SPT launcher, which logs
// into its own last profile.
//
public partial class PlayViewModel
{
    private readonly DispatcherTimer _quickPoll = new() { Interval = TimeSpan.FromSeconds(5) };

    private bool _quickStarted;

    private static readonly HashSet<string> QuickInputs =
    [
        nameof(IsDirectLaunchOn), nameof(SelectedProfile), nameof(Server), nameof(Client), nameof(IsPlaying),
        nameof(IsWaitingForServer), nameof(IsGameRunning), nameof(PlayStatus), nameof(Message), nameof(IsWaitingForKeepUp),
    ];

    public bool QuickPlaysDirect => IsDirectLaunchOn && SelectedProfile is not null;

    public string QuickPlayLabel => QuickPlaysDirect
        ? Text(Strings.QuickPlay_PlayAsFormat, SelectedProfile!.Title)
        : Strings.QuickPlay_ServerAndLauncher;

    public bool CanQuickPlay =>
        Server?.Exists == true && !IsPlaying && !IsWaitingForServer && !IsWaitingForKeepUp && !IsGameRunning && !IsSearching
        && (QuickPlaysDirect || Client?.CanLaunch == true);

    // What a quick play is doing, for a button away from the Play card. Null when it is not running.
    public string? QuickPlayStatus => IsPlaying ? PlayStatus : IsWaitingForServer || IsWaitingForKeepUp ? Message : null;

    // The button's second line: what it is doing, or what pressing it will do.
    public string QuickPlayLine => QuickPlayStatus ?? QuickPlayLabel;

    //
    // Called once by whatever shows the button. Keeps the state the button reads current while no
    // page that shows this is on screen - the server, the launcher and the game only, with the
    // profiles read once; the pages' own poll does the rest while one is open.
    //
    public void StartQuickPolling()
    {
        if (_quickStarted) return;
        _quickStarted = true;

        _quickPoll.Tick += (_, _) =>
        {
            if (_pollUsers == 0 || _windowAway) _ = QuickPollAsync(readProfiles: Profiles.Count == 0);
        };

        RefreshQuick(readProfiles: true);
        _quickPoll.Start();
    }

    private static readonly StepTotals QuickTimes = new("Play", "QuickPoll", TimeSpan.FromMinutes(1));

    private void RefreshQuick(bool readProfiles)
    {
        var timer = new StepTimer();
        var installPath = AppServices.SptEnvironment.InstallPath;
        var settings = new SettingsService().Snapshot();
        var readings = ReadProcesses(installPath, settings, withHeadless: false);
        timer.Lap("processes");

        ApplyQuick(installPath, settings, readings, readProfiles, timer);
    }

    private bool _quickPolling;

    private async Task QuickPollAsync(bool readProfiles)
    {
        if (_quickPolling || _polling) return;
        _quickPolling = true;
        try
        {
            var timer = new StepTimer();
            var installPath = AppServices.SptEnvironment.InstallPath;
            var settings = new SettingsService().Snapshot();
            var readings = await Task.Run(() => ReadProcesses(installPath, settings, withHeadless: false));
            timer.Lap("background");

            if (!string.Equals(installPath, AppServices.SptEnvironment.InstallPath, StringComparison.OrdinalIgnoreCase)) return;
            ApplyQuick(installPath, settings, readings, readProfiles, timer);
        }
        finally
        {
            _quickPolling = false;
        }
    }

    private void ApplyQuick(string? installPath, AppSettings settings, ProcessReadings readings, bool readProfiles, StepTimer timer)
    {
        Server = readings.Server;
        Client = readings.Client;
        RefreshGame(settings, readings.GameRunning);
        timer.Lap("game");
        RefreshDirect(installPath, settings, readProfiles);
        timer.Lap("profiles");
        QuickTimes.Add(timer);
    }

    // Whether what is being started was asked for with Quick play, which can be pressed on any page.
    private bool _isQuickPlay;

    [RelayCommand(CanExecute = nameof(CanQuickPlay))]
    private async Task QuickPlayAsync()
    {
        Refresh();
        if (!CanQuickPlay) return;

        if (QuickPlaysDirect)
        {
            AppLog.Info("Launch", $"quick play as {SelectedProfile!.Title}");
            await PlayAsync();
            if (PlayStatusIsError) AppNavigation.ShowPlayProblem();
            return;
        }

        AppLog.Info("Launch", "quick play: server and launcher");

        if (!await WaitForKeepUpAsync(m => Message = m)) return;

        _isQuickPlay = true;
        try
        {
            if (Server?.IsRunning == true) Start(SptLaunchTarget.Client);
            else await StartServerAndWaitAsync(new SettingsService().Load(), openLauncher: true);
        }
        finally
        {
            _isQuickPlay = false;
        }

        if (HasError) AppNavigation.ShowPlayProblem();
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);

        if (e.PropertyName is not { } name || !QuickInputs.Contains(name)) return;

        base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(QuickPlaysDirect)));
        base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(QuickPlayLabel)));
        base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(CanQuickPlay)));
        base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(QuickPlayStatus)));
        base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(QuickPlayLine)));
        QuickPlayCommand.NotifyCanExecuteChanged();
    }
}
