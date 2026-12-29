using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Net.Http;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using TCFModManager.App.Localization;
using TCFModManager.App.Services;
using TCFModManager.Core.Services;
using TCFModManager.Core.SpModApi;

namespace TCFModManager.App.ViewModels;

//
// OPEN-87 Part C: the startup checklist. One list of what the app does as it opens, shown by the
// splash window until the start page can be used (C-Q4, see StartupWindows). The same list covers the
// main window while Refresh reads the catalog from sp-mod, with just the catalog step.
//
public sealed partial class StartupViewModel : LocalizedViewModel
{
    private readonly Dictionary<StartupStep, StartupStepViewModel> _byStep = [];
    private bool _begun;
    private bool _ready;
    private bool _catalogReadLive;

    public StartupViewModel()
    {
        foreach (var step in Enum.GetValues<StartupStep>())
        {
            var vm = new StartupStepViewModel(step, step is StartupStep.ServerMap or StartupStep.KeepUp or StartupStep.AppUpdate);
            _byStep[step] = vm;
            Steps.Add(vm);
        }
    }

    public ObservableCollection<StartupStepViewModel> Steps { get; } = [];

    [ObservableProperty]
    private bool _isShown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    [NotifyPropertyChangedFor(nameof(VisibleSteps))]
    private bool _isCatalogRead;

    [ObservableProperty]
    private bool _showsFirstReadNote;

    public string Title => IsCatalogRead ? Strings.Startup_CatalogReadTitle : Strings.Startup_Title;

    public IReadOnlyList<StartupStepViewModel> VisibleSteps => IsCatalogRead ? [this[StartupStep.ModCatalog]] : Steps;

    public bool IsStarting => !_ready;

    public StartupStepViewModel this[StartupStep step] => _byStep[step];

    public event EventHandler? Ready;

    public void Preparing() =>
        this[StartupStep.GettingReady].Set(StartupStepState.Working, () => Strings.Startup_Preparing);

    public void ShowInWindow()
    {
        if (!_ready) IsShown = true;
    }

    public void Prepared(int unfinishedInstalls) =>
        this[StartupStep.GettingReady].Set(StartupStepState.Done, () => unfinishedInstalls > 0
            ? Strings.Startup_UnfinishedInstalls(unfinishedInstalls)
            : Strings.Startup_ReadyFact);

    public void Begin()
    {
        if (_begun) return;
        _begun = true;

        if (this[StartupStep.GettingReady] is { IsWaiting: true } or { IsWorking: true }) Prepared(0);

        AppServices.ModCache.PropertyChanged += OnCatalogChanged;

        _ = RunForegroundAsync();
        _ = ReadListsAsync();
        BeginServerMap();
        BeginAppUpdate();
    }

    public void PageReady(string page)
    {
        if (_ready) return;
        _ready = true;

        StartupTimeline.Ready(page);
        IsShown = false;
        ShowsFirstReadNote = false;
        OnPropertyChanged(nameof(IsStarting));
        Ready?.Invoke(this, EventArgs.Empty);
    }

    public void PageReadyWhenDrawn(string page)
    {
        if (_ready || Application.Current?.Dispatcher is not { } dispatcher) return;

        _ = dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => PageReady(page));
    }

    public void InstalledReading()
    {
        var step = this[StartupStep.InstalledMods];
        if (step.IsWaiting) step.Set(StartupStepState.Working, () => Strings.Startup_InstalledReading);
    }

    public void InstalledFound(int mods, int updates)
    {
        var step = this[StartupStep.InstalledMods];
        if (step.IsDone || step.IsSkipped) return;

        step.Set(StartupStepState.Done, () => updates > 0
            ? Sentences(Strings.Startup_InstalledFound(mods, mods), Strings.Startup_InstalledUpdates(updates, updates))
            : Strings.Startup_InstalledFound(mods, mods));
    }

    public void InstalledSkipped()
    {
        var step = this[StartupStep.InstalledMods];
        if (step.IsWaiting || step.IsWorking) step.Set(StartupStepState.Skipped, () => Strings.Common_NoSptInstallFolder);
    }

    private async Task RunForegroundAsync()
    {
        var spt = this[StartupStep.SptVersions];
        spt.Set(StartupStepState.Working);
        try
        {
            await AppServices.SptCatalog.EnsureLoadedAsync();
            var releases = AppServices.SptCatalog.Releases.Count;
            var installed = AppServices.SptEnvironment.InstalledVersion;

            spt.Set(releases == 0 ? StartupStepState.Failed : StartupStepState.Done, () => releases == 0
                ? Strings.Startup_SptVersionsFailed
                : Sentences(
                    string.IsNullOrWhiteSpace(installed) ? null : LocalizationService.Text(Strings.Startup_YourSptFormat, installed),
                    Strings.Startup_SptReleases(releases, releases)));
        }
        catch (Exception ex)
        {
            spt.Set(StartupStepState.Failed, () => Describe(ex));
        }

        var catalog = this[StartupStep.ModCatalog];
        if (!catalog.IsWorking) catalog.Set(StartupStepState.Working, () => Strings.Startup_ReadingSavedCopy);
        try
        {
            await AppServices.ModCache.EnsureLoadedAsync();
            SetCatalogDone();
        }
        catch (Exception ex)
        {
            catalog.Set(StartupStepState.Failed, () => Describe(ex));
        }

        var addons = this[StartupStep.Addons];
        addons.Set(StartupStepState.Working);
        try
        {
            await AppServices.Addons.EnsureLoadedAsync();
            var count = AppServices.Addons.AllAddons.Count;
            addons.Set(StartupStepState.Done, () => Strings.Startup_Addons(count, count));
        }
        catch (Exception ex)
        {
            addons.Set(StartupStepState.Failed, () => Describe(ex));
        }
    }

    private void SetCatalogDone()
    {
        var count = AppServices.ModCache.AllMods.Count;
        var readAt = AppServices.ModCache.LastReadAt;

        this[StartupStep.ModCatalog].Set(StartupStepState.Done, () => _catalogReadLive || readAt is not { } at
            ? Strings.Startup_CatalogRead(count, count)
            : Strings.Startup_CatalogFromCopy(count, count, When(at)));
    }

    private void OnCatalogChanged(object? sender, PropertyChangedEventArgs e)
    {
        var cache = AppServices.ModCache;
        var catalog = this[StartupStep.ModCatalog];

        if (e.PropertyName == nameof(ModCacheViewModel.IsLoading))
        {
            if (cache.IsLoading)
            {
                if (_ready)
                {
                    _catalogReadLive = true;
                    catalog.Set(StartupStepState.Working, () => Strings.Startup_CatalogStarting);
                    IsCatalogRead = true;
                    IsShown = true;
                }
                else
                {
                    _catalogReadLive = true;
                    ShowsFirstReadNote = true;
                    catalog.Set(StartupStepState.Working, () => Strings.Startup_CatalogStarting);
                }
            }
            else if (IsCatalogRead)
            {
                SetCatalogDone();
                IsCatalogRead = false;
                IsShown = false;
            }

            return;
        }

        if (cache.IsLoading && e.PropertyName == nameof(ModCacheViewModel.WaitingFor) && cache.WaitingFor is { } wait)
        {
            catalog.ShowFact(() => DownloadProblems.SpModWait(wait));
            return;
        }

        if (!cache.IsLoading || e.PropertyName is not (nameof(ModCacheViewModel.LoadedCount) or nameof(ModCacheViewModel.TotalCount))) return;

        var loaded = cache.LoadedCount;
        var total = cache.TotalCount;
        if (total > 0) catalog.ShowProgress(loaded, total, () => LocalizationService.Text(Strings.Startup_CatalogProgressFormat, loaded, total));
    }

    private async Task ReadListsAsync()
    {
        var step = this[StartupStep.ModLists];
        step.Set(StartupStepState.Working);
        try
        {
            var (count, following, serving) = await Task.Run(() =>
            {
                var store = AppServices.ModLists;
                return (store.Load().Lists.Count, store.GetActive()?.Name, store.GetPublished()?.Name);
            });

            step.Set(StartupStepState.Done, () => Sentences(
                Strings.Startup_Lists(count, count),
                following is null ? null : LocalizationService.Text(Strings.Startup_ListsFollowingFormat, following),
                serving is null ? null : LocalizationService.Text(Strings.Startup_ListsServingFormat, serving)));
        }
        catch (Exception ex)
        {
            step.Set(StartupStepState.Failed, () => Describe(ex));
        }
    }

    private void BeginServerMap()
    {
        var map = AppServices.ServerMap;
        var mapStep = this[StartupStep.ServerMap];
        var keepUp = this[StartupStep.KeepUp];

        var connect = map.ConnectOnStartupAsync();
        _ = StartupTimeline.Track(StartupPoint.ServerMapConnect, connect);

        if (!map.IsPageEnabled || !map.IsConfigured)
        {
            mapStep.Set(StartupStepState.Skipped, () => Strings.Startup_ServerMapNotSetUp);
            keepUp.Set(StartupStepState.Skipped, () => Strings.Startup_KeepUpOff);
            return;
        }

        var host = map.HostInput?.Trim();
        mapStep.Set(StartupStepState.Working, () => LocalizationService.Text(Strings.Startup_ServerMapConnectingFormat, host));
        if (!map.KeepUpWithServer) keepUp.Set(StartupStepState.Skipped, () => Strings.Startup_KeepUpOff);

        _ = WatchServerMapAsync(connect, host);
    }

    private async Task WatchServerMapAsync(Task connect, string? host)
    {
        var map = AppServices.ServerMap;
        var mapStep = this[StartupStep.ServerMap];
        var keepUp = this[StartupStep.KeepUp];

        try
        {
            await connect;
        }
        catch (Exception ex)
        {
            mapStep.Set(StartupStepState.Failed, () => Describe(ex));
            if (!keepUp.IsSkipped) keepUp.Set(StartupStepState.Skipped, () => Strings.Startup_KeepUpWaitsForMap);
            return;
        }

        if (!map.IsConnected)
        {
            var probe = map.Probe;
            mapStep.Set(StartupStepState.Failed, () => probe is null ? null : ServerMapProblems.Describe(probe));
            if (!keepUp.IsSkipped) keepUp.Set(StartupStepState.Skipped, () => Strings.Startup_KeepUpWaitsForMap);
            return;
        }

        mapStep.Set(StartupStepState.Done, () => LocalizationService.Text(Strings.Startup_ServerMapConnectedFormat, host));
        if (keepUp.IsSkipped) return;

        var updater = AppServices.ServerAutoUpdate;
        if (!updater.IsRunning)
        {
            SetKeepUpDone(updater.LastRun);
            return;
        }

        var listName = map.List?.Name;
        keepUp.Set(StartupStepState.Working, () => LocalizationService.Text(Strings.Startup_KeepUpRunningFormat, listName));

        void OnUpdaterChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(ServerAutoUpdater.IsRunning) || updater.IsRunning) return;

            updater.PropertyChanged -= OnUpdaterChanged;
            SetKeepUpDone(updater.LastRun);
        }

        updater.PropertyChanged += OnUpdaterChanged;
    }

    private void SetKeepUpDone(ServerAutoUpdateRun? run) =>
        this[StartupStep.KeepUp].Set(StartupStepState.Done, () => run switch
        {
            null => Strings.Startup_KeepUpNothingToDo,
            { IsWaiting: true } => Strings.Startup_KeepUpWaitingForSpt,
            { ChangedAnything: true } => LocalizationService.Text(Strings.Startup_KeepUpChangedFormat, run.ListName, run.Revision),
            _ => LocalizationService.Text(Strings.Startup_KeepUpUpToDateFormat, run.ListName, run.Revision),
        });

    private void BeginAppUpdate()
    {
        var step = this[StartupStep.AppUpdate];
        step.Set(StartupStepState.Working, () => Strings.Startup_AppUpdateChecking);

        var check = AppServices.AppUpdate.CheckOnStartupAsync();
        _ = StartupTimeline.Track(StartupPoint.AppUpdateCheck, check);
        _ = WatchAppUpdateAsync(check);
    }

    private async Task WatchAppUpdateAsync(Task check)
    {
        var step = this[StartupStep.AppUpdate];
        var app = AppServices.AppUpdate;

        try
        {
            await check;
        }
        catch (Exception ex)
        {
            step.Set(StartupStepState.Failed, () => Describe(ex));
            return;
        }

        if (app.CheckError is { } error) step.Set(StartupStepState.Failed, () => error);
        else if (app.UpdateAvailable)
        {
            var latest = app.LatestVersion;
            step.Set(StartupStepState.Done, () => LocalizationService.Text(Strings.Startup_AppUpdateAvailableFormat, latest));
        }
        else step.Set(StartupStepState.Done, () => Strings.Startup_AppUpdateUpToDate);
    }

    private static string Describe(Exception ex) => ex switch
    {
        SpModApiException or HttpRequestException => ApiProblems.Describe(ex),
        OperationCanceledException => Strings.Startup_TimedOut,
        _ => LocalizationService.Text(Strings.Startup_FailedFormat, ex.Message),
    };

    private static string When(DateTimeOffset at)
    {
        var local = at.ToLocalTime();
        return local.Date == DateTimeOffset.Now.Date ? ClockText.Time(local) : ClockText.DateAndTime(local);
    }

    private static string Sentences(params string?[] parts) =>
        string.Join(Strings.Common_SentenceSeparator, parts.Where(p => !string.IsNullOrEmpty(p)));
}
