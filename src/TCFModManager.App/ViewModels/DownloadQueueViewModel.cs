using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Threading.Channels;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TCFModManager.App.Localization;
using TCFModManager.App.Services;
using TCFModManager.App.Views;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using TCFModManager.Core.SpModApi;

namespace TCFModManager.App.ViewModels;

// App-lifetime download queue: up to three downloads at once, installs one at a time in the order queued (OPEN-12 F7), each item's dependencies resolved before it downloads.
public sealed partial class DownloadQueueViewModel : LocalizedViewModel
{
    private static string Text(string format, params object?[] values) =>
        LocalizationService.Text(format, values);

    private readonly Channel<DownloadQueueItemViewModel> _channel = Channel.CreateUnbounded<DownloadQueueItemViewModel>();

    public ObservableCollection<DownloadQueueItemViewModel> Items { get; } = [];

    //
    // The whole queue's state, one value per box: how far through it is, how much is left to fetch
    // and how long that should take. Worth having at all because a mod list can queue forty items
    // at once - per-card progress answers "how is this one doing", not "how long until I can play".
    //
    // Split into separate values rather than one line so DownloadsPage can give each its own fixed
    // container; run together they shuffle sideways every time a figure changes width.
    //
    [ObservableProperty]
    private bool _hasSummary;

    // "1 of 2 done"
    [ObservableProperty]
    private string _summaryProgress = NoValue;

    // "85.3 MB"
    [ObservableProperty]
    private StatFigure _summaryRemaining = StatFigure.None;

    // How many queued items The Forge gave no size for, so the remaining figure never silently
    // under-reports. Its own box rather than a note on the remaining one, which would make that box
    // change width as items resolve.
    [ObservableProperty]
    private bool _hasUnsized;

    [ObservableProperty]
    private string _summaryUnsized = NoValue;

    // "11s"
    [ObservableProperty]
    private string _summaryEta = NoValue;

    // "612.4 MB (5 of 8)" - exact sizes of the installs already downloaded, out of how many are queued to install.
    [ObservableProperty]
    private bool _hasUnpackedSummary;

    [ObservableProperty]
    private StatFigure _summaryUnpacked = StatFigure.None;

    private const string NoValue = "\u2014";

    // OPEN-52 N14: while paused nothing new starts and downloads under way stop, carrying on after Resume; an install under way finishes.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PauseLabel))]
    [NotifyPropertyChangedFor(nameof(PauseSymbol))]
    private bool _isPaused;

    public string PauseLabel => IsPaused ? Strings.Downloads_Resume : Strings.Downloads_Pause;

    public string PauseSymbol => IsPaused ? "Play24" : "Pause24";

    // OPEN-52 N15: the queue was paused before it started because the drive looks too full.
    [ObservableProperty]
    private string? _spaceWarning;

    private bool _spaceChecked;

    private readonly DownloadPause _transfers = new();

    private readonly RememberedDownloadStore _remembered = new();

    // Every unfinished item but one installing, kept for the next start; the queue is paused on the way out.
    public void Remember()
    {
        var kept = Items.Where(i => !i.IsFinished && (i.Status != DownloadQueueItemStatus.Installing || InstallGate.IsClosing)).ToList();
        if (kept.Count == 0)
        {
            _remembered.Clear();
            return;
        }

        IsPaused = true;

        var index = kept.Select((item, at) => (item, at)).ToDictionary(p => p.item, p => p.at);
        int? IndexOf(DownloadQueueItemViewModel? item) => item is not null && index.TryGetValue(item, out var at) ? at : null;

        _remembered.Save([.. kept.Select(item => new RememberedDownload
        {
            Target = item.Target,
            VersionLabel = item.VersionLabel,
            VersionId = item.Version is { Id: > 0 } version ? version.Id : null,
            InstallPath = item.InstallPath,
            CheckDependencies = item.CheckDependencies,
            Asked = item.Asked,
            DownloadOnly = item.DownloadOnly,
            DownloadSubfolder = item.DownloadSubfolder,
            TotalBytes = item.TotalBytes,
            ArchivePath = item.ArchivePath,
            DependencyOf = IndexOf(kept.FirstOrDefault(parent => parent.Dependencies.Contains(item))),
            InstallsBefore = IndexOf(item.InstallsBefore),
            UpdatesWith = [.. item.UpdatesWith],
        })]);

        AppLog.Info("Downloads", $"kept {kept.Count} unfinished download(s) for next time");
    }

    // The downloads Remember kept, back on the queue and paused.
    public void RestoreRemembered()
    {
        var remembered = _remembered.Load();
        if (remembered.Count == 0) return;

        _remembered.Clear();
        IsPaused = true;

        var restored = new List<DownloadQueueItemViewModel>(remembered.Count);
        foreach (var entry in remembered)
        {
            if (entry.ArchivePath is { } path) QueueArchives.Keep(path);

            var item = Enqueue(
                entry.Target,
                entry.VersionLabel,
                entry.InstallPath,
                () => RememberedVersions.ResolveAsync(AppServices.SpModApi, entry),
                checkDependencies: entry.CheckDependencies,
                dependencyOf: entry.DependencyOf is { } parent && parent < restored.Count ? restored[parent] : null,
                totalBytes: entry.TotalBytes,
                downloadOnly: entry.DownloadOnly,
                downloadSubfolder: entry.DownloadSubfolder);

            item.Asked = entry.Asked;
            item.ArchivePath = entry.ArchivePath;
            item.UpdatesWith = entry.UpdatesWith.ToHashSet();
            item.Progress = RememberedProgress(entry);
            item.StatusMessage = Strings.Downloads_PausedWaiting;
            restored.Add(item);
        }

        for (var at = 0; at < remembered.Count; at++)
        {
            if (remembered[at].InstallsBefore is not { } before || before >= restored.Count) continue;
            restored[at].InstallsBefore = restored[before];
            restored[before].InstallsFirst.Add(restored[at]);
        }

        AppLog.Info("Downloads", $"brought back {restored.Count} unfinished download(s), paused");
    }

    private static double RememberedProgress(RememberedDownload entry)
    {
        if (entry.ArchivePath is not { } path || entry.TotalBytes is not { } total || total <= 0) return 0;
        if (!entry.DownloadOnly && File.Exists(path)) return 1;

        var part = entry.DownloadOnly ? path : path + ".part";
        return File.Exists(part) ? Math.Min(1, new FileInfo(part).Length / (double)total) : 0;
    }

    partial void OnIsPausedChanged(bool value)
    {
        if (value) _transfers.Pause();
        else _transfers.Resume();

        UpdateSummary();
    }

    [RelayCommand]
    private void TogglePause()
    {
        if (IsPaused) Resume();
        else
        {
            IsPaused = true;
            AppLog.Info("Downloads", "queue paused");
        }
    }

    [RelayCommand]
    private void DownloadAnyway()
    {
        AppLog.Info("Downloads", "free-space warning overridden");
        Resume();
    }

    private void Resume()
    {
        SpaceWarning = null;
        IsPaused = false;
        AppLog.Info("Downloads", "queue resumed");
    }

    private async Task WaitToStartAsync(DownloadQueueItemViewModel item, CancellationToken token)
    {
        CheckSpaceOnce(item);

        while (IsPaused)
        {
            item.StatusMessage = Strings.Downloads_PausedWaiting;
            await _transfers.WaitAsync(token);
        }
    }

    private void CheckSpaceOnce(DownloadQueueItemViewModel item)
    {
        if (_spaceChecked) return;
        _spaceChecked = true;

        var bytes = Items.Where(i => !i.IsFinished && !i.DownloadOnly).Sum(i => i.TotalBytes ?? 0);
        var folders = new[] { item.InstallPath, QueueArchives.Folder(item.InstallPath) };

        if (FreeSpaceCheck.Find(bytes, folders) is not { } shortfall) return;

        AppLog.Warn("Downloads", $"paused before starting: {shortfall.DriveName} has {shortfall.AvailableBytes} bytes free, the queue needs about {shortfall.RequiredBytes}");
        SpaceWarning = Text(Strings.Downloads_SpaceWarningFormat, shortfall.DriveName,
            DownloadQueueItemViewModel.SizeLabel(shortfall.RequiredBytes), DownloadQueueItemViewModel.SizeLabel(shortfall.AvailableBytes));
        IsPaused = true;
    }

    // ---- OPEN-12 A7: the downloads bar along the bottom of the window (Views/DownloadsBar) ----------
    //
    // Shown only while the queue has work, and for a few seconds after it finishes (Chris,
    // 2026-10-06), so it takes no room when nothing is happening.

    [ObservableProperty]
    private bool _barVisible;

    // "Downloading" / "Installing" while the queue has work, "Downloads finished" after.
    [ObservableProperty]
    private string _barTitle = string.Empty;

    // What is happening now - "SAIN 4.4.3 - 2 of 5 done".
    [ObservableProperty]
    private string _barDetail = string.Empty;

    // How far the whole queue is, 0 to 1: finished items count whole, the rest by how far along they are.
    [ObservableProperty]
    private double _barFraction;

    private static readonly TimeSpan BarLinger = TimeSpan.FromSeconds(5);
    private System.Windows.Threading.DispatcherTimer? _barTimer;
    private bool _barBusy;

    // Raised after an item finishes installing successfully. BrowseViewModel subscribes to refresh its cards' install/update status dots.
    public event EventHandler? ItemInstalled;

    private readonly List<InstalledModRecord> _installedThisRun = [];

    public DownloadQueueViewModel()
    {
        _ = PrepareLoopAsync();
        _ = InstallLoopAsync();
    }

    // Adds a request to the end of the queue and returns immediately; the download/install
    // happens later when the worker reaches it. When <paramref name="dependencyOf"/> is set, the
    // new item is registered against it so cancelling that item cancels this one too.
    //
    // <paramref name="downloadOnly"/> saves the archive for the user to install instead (Monitor
    // mode). A dependency takes its parent's value, whatever is passed here.
    public DownloadQueueItemViewModel Enqueue(
        InstallTarget target,
        string versionLabel,
        string installPath,
        Func<Task<ModVersion?>> resolveVersion,
        bool checkDependencies = true,
        DownloadQueueItemViewModel? dependencyOf = null,
        long? totalBytes = null,
        bool downloadOnly = false,
        string? downloadSubfolder = null,
        bool attended = false)
    {
        if (dependencyOf is not null)
        {
            downloadOnly = dependencyOf.DownloadOnly;
            downloadSubfolder = dependencyOf.DownloadSubfolder;
            attended = dependencyOf.CanAskEdition;
        }

        if (Items.FirstOrDefault(i => !i.IsFinished
                && i.Target.Id == target.Id
                && i.Target.IsAddon == target.IsAddon
                && i.DownloadOnly == downloadOnly
                && string.Equals(i.InstallPath, installPath, StringComparison.OrdinalIgnoreCase)) is { } already)
        {
            AppLog.Info("Downloads", $"{target.Name}: already in the queue ({already.VersionLabel}); not queued again");
            return already;
        }

        var item = new DownloadQueueItemViewModel(
            target, versionLabel, installPath, resolveVersion, checkDependencies, totalBytes,
            downloadOnly, downloadSubfolder);
        item.CanAskEdition = attended && !downloadOnly;
        dependencyOf?.AddDependency(item);
        item.PropertyChanged += OnItemChanged;

        // How a failed card gets to go round again. The channel is the queue's, so the card asks
        // rather than writing to it - and an item that was never enqueued has no retry, which is
        // what CanRetry checks.
        item.Requeue = queued => _channel.Writer.TryWrite(queued);

        TrimFinished();
        Items.Add(item);
        if (!downloadOnly && AppServices.ServerRun is { Step: ServerRunStep.Installing } run && run.IsFor(installPath)) _runItems.Add(item);
        _channel.Writer.TryWrite(item);
        UpdateSummary();
        return item;
    }

    private const int FinishedKept = 100;

    // OPEN-88 MEM5: the oldest completed and cancelled cards beyond the last 100 go. Failed ones stay
    // until Clear finished, since they can still be retried.
    private void TrimFinished()
    {
        var finished = Items.Where(i => i.Status is DownloadQueueItemStatus.Completed or DownloadQueueItemStatus.Cancelled).ToList();
        if (finished.Count < FinishedKept) return;

        foreach (var old in finished.Take(finished.Count - FinishedKept + 1))
        {
            old.PropertyChanged -= OnItemChanged;
            Items.Remove(old);
        }
    }

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DownloadQueueItemViewModel.Status)
            or nameof(DownloadQueueItemViewModel.Progress)
            or nameof(DownloadQueueItemViewModel.TotalBytes)
            or nameof(DownloadQueueItemViewModel.IsTransferPaused)
            or nameof(DownloadQueueItemViewModel.IsWaitingForSpt)
            or nameof(DownloadQueueItemViewModel.UnpackedBytes))
        {
            UpdateSummary();
        }
    }

    //
    // Sizes come from the catalog's content_length, so they are known for a mod list apply (which
    // resolves every version before queueing) and fill in one at a time for anything else. The
    // estimate is deliberately built from what is known rather than extrapolated over what isn't -
    // it says how much is left to fetch, and only adds a time once a real rate has been observed.
    //
    private void UpdateSummary()
    {
        var unfinished = Items.Where(i => !i.IsFinished).ToList();

        UpdateServerButtons(unfinished);
        UpdateBar(unfinished);

        if (unfinished.Count == 0)
        {
            HasSummary = false;
            HasUnsized = false;
            HasUnpackedSummary = false;
            SummaryProgress = SummaryEta = SummaryUnsized = NoValue;
            SummaryRemaining = SummaryUnpacked = StatFigure.None;

            // Still notified on the way out: a queue that has just finished with failures in it is
            // exactly when the retry button has to appear.
            OnPropertyChanged(nameof(HasRetryable));
            OnPropertyChanged(nameof(RetryLabel));
            return;
        }

        var done = Items.Count - unfinished.Count;
        var remaining = unfinished.Sum(i => i.RemainingBytes ?? 0);
        var unknown = unfinished.Count(i => i.RemainingBytes is null);

        HasSummary = true;
        SummaryProgress = Text(Strings.Downloads_SummaryProgressFormat, done, Items.Count);

        SummaryRemaining = remaining > 0 ? DownloadQueueItemViewModel.LiveSizeFigure(remaining) : StatFigure.None;

        HasUnsized = unknown > 0;
        // Just the count: the caption above this box already says what they are, so there is no
        // sentence for a plural to agree with.
        SummaryUnsized = unknown.ToString(CultureInfo.CurrentCulture);

        // Every download running now together - up to three at once (OPEN-12 F7).
        var rate = unfinished.Sum(i => i.BytesPerSecond ?? 0);
        SummaryEta = remaining > 0 && rate > 0
            ? DownloadQueueItemViewModel.RemainingLabel(TimeSpan.FromSeconds(remaining / rate))
            : NoValue;

        var installs = unfinished.Where(i => !i.DownloadOnly).ToList();
        var unpacked = installs.Where(i => i.UnpackedBytes is not null).ToList();
        HasUnpackedSummary = installs.Count > 0;
        SummaryUnpacked = unpacked.Count > 0
            ? DownloadQueueItemViewModel.SizeFigure(unpacked.Sum(i => i.UnpackedBytes!.Value))
                .Within(Strings.Downloads_SummaryUnpackedFormat, unpacked.Count, installs.Count)
            : StatFigure.None;

        OnPropertyChanged(nameof(HasRetryable));
        OnPropertyChanged(nameof(RetryLabel));
    }

    // The bar's text is set as the queue moves, so a language change has it written again.
    protected internal override void RefreshText()
    {
        base.RefreshText();
        UpdateSummary();
    }

    private void UpdateBar(List<DownloadQueueItemViewModel> unfinished)
    {
        var total = Items.Count;
        var done = total - unfinished.Count;

        if (unfinished.Count > 0)
        {
            _barTimer?.Stop();
            _barBusy = true;
            BarVisible = true;

            var installing = unfinished.FirstOrDefault(i => i.Status == DownloadQueueItemStatus.Installing);
            var current = installing
                ?? unfinished.FirstOrDefault(i => i.Status == DownloadQueueItemStatus.Downloading && i.Progress < 1)
                ?? unfinished[0];

            var waitingForSpt = installing is null
                && unfinished.Any(i => i.IsWaitingForSpt)
                && !unfinished.Any(i => i.Status == DownloadQueueItemStatus.Downloading && i.Progress < 1);

            BarTitle = IsPaused && installing is null
                ? Strings.Downloads_BarPaused
                : RunTitle() is { } runTitle ? runTitle
                : installing is not null ? Strings.Downloads_BarInstalling
                : waitingForSpt ? Strings.Downloads_BarWaitingForSpt
                : Strings.Downloads_BarDownloading;
            BarDetail = Text(Strings.Downloads_BarDetailFormat, current.ModName, current.VersionLabel, done, total);

            // A download is most of an item's time; installing it is the rest.
            var partly = unfinished.Sum(i => i.Progress * 0.8 + (i.Status == DownloadQueueItemStatus.Installing ? 0.1 : 0));
            BarFraction = total == 0 ? 0 : Math.Clamp((done + partly) / total, 0, 1);
            return;
        }

        if (!_barBusy && !_barShowsRun && !AppServices.ServerRun.IsActive) return;

        if (_barBusy)
        {
            // The queue has just emptied: say so for a moment, then step out of the way.
            _barBusy = false;
            System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Background, new Action(AppServices.ListFollower.QueueEmptied));
            System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Background, new Action(OfferKeptContent));
            _spaceChecked = false;
            SpaceWarning = null;
            _finishedDetail = Items.Any(i => i.Status is DownloadQueueItemStatus.Failed)
                ? Strings.Downloads_BarSomeFailed
                : Text(Strings.Downloads_BarDoneFormat, Items.Count(i => i.Status == DownloadQueueItemStatus.Completed), total);
        }

        BarFraction = 1;

        // OPEN-87 Part A: the server is still down for the run, or starting again.
        if (AppServices.ServerRun.IsActive && RunTitle() is { } title)
        {
            _barTimer?.Stop();
            _barShowsRun = true;
            BarVisible = true;
            BarTitle = title;
            BarDetail = string.Empty;
            return;
        }

        BarTitle = Strings.Downloads_BarFinished;
        BarDetail = _barShowsRun && AppServices.ServerRun.Note is { } note ? note : _finishedDetail;
        _barShowsRun = false;

        _barTimer ??= new System.Windows.Threading.DispatcherTimer { Interval = BarLinger };
        _barTimer.Tick -= OnBarTimer;
        _barTimer.Tick += OnBarTimer;
        _barTimer.Start();
    }

    private void OnBarTimer(object? sender, EventArgs e)
    {
        _barTimer?.Stop();
        if (!_barBusy && !_barShowsRun) BarVisible = false;
    }

    // ---- OPEN-87 Part A: stop the server, install, start it again (Services/ServerUpdateRun) ----

    private bool _barShowsRun;
    private string _finishedDetail = string.Empty;

    // What this run installs: what was waiting when the server stopped, and anything queued for the
    // same install while it is down (A-Q4).
    private readonly HashSet<DownloadQueueItemViewModel> _runItems = [];

    [ObservableProperty]
    private bool _canStopServerForUpdates;

    public string? ServerRunNote => AppServices.ServerRun.Note;

    public bool HasServerRunNote => ServerRunNote is not null;

    private static bool IsServerExe(string executable) =>
        !executable.StartsWith("EscapeFromTarkov", StringComparison.OrdinalIgnoreCase) && !NativeServer.Is(executable);

    private static bool ForInstall(DownloadQueueItemViewModel item, string installPath) =>
        !item.IsFinished && !item.DownloadOnly && string.Equals(item.InstallPath, installPath, StringComparison.OrdinalIgnoreCase);

    private static bool WaitsOnServer(DownloadQueueItemViewModel item) =>
        !item.IsFinished && !item.DownloadOnly && item.IsWaitingForSpt && item.WaitingFor.Any(IsServerExe);

    internal bool HasDownloadsFor(string installPath) =>
        Items.Any(i => ForInstall(i, installPath) && !i.IsWaitingForSpt
            && (i.Status == DownloadQueueItemStatus.Pending || (i.Status == DownloadQueueItemStatus.Downloading && i.Progress < 1)));

    internal bool IsBusyFor(string installPath) =>
        Items.Any(i => ForInstall(i, installPath)
            && (!i.IsWaitingForSpt || i.WaitingFor.Any(IsServerExe))
            && (!IsPaused || i.Status == DownloadQueueItemStatus.Installing));

    internal bool WaitsOnServer(string installPath) =>
        Items.Any(i => WaitsOnServer(i) && string.Equals(i.InstallPath, installPath, StringComparison.OrdinalIgnoreCase));

    internal DownloadQueueItemViewModel? FirstWaitingOnServer() => Items.FirstOrDefault(WaitsOnServer);

    internal void ServerStopped(string installPath)
    {
        _runItems.Clear();
        foreach (var item in Items.Where(i => ForInstall(i, installPath))) _runItems.Add(item);
        UpdateSummary();
    }

    internal void ServerRunEnded()
    {
        _runItems.Clear();
        UpdateSummary();
    }

    internal void ServerRunChanged()
    {
        OnPropertyChanged(nameof(ServerRunNote));
        OnPropertyChanged(nameof(HasServerRunNote));
        UpdateSummary();
    }

    private string? RunTitle()
    {
        var run = AppServices.ServerRun;
        return run.Step switch
        {
            ServerRunStep.WaitingForDownloads => Strings.Downloads_BarRunWaitingForDownloads,
            ServerRunStep.WaitingForRaid => Strings.Downloads_BarWaitingForRaid,
            ServerRunStep.Stopping => Strings.Downloads_BarStoppingServer,
            ServerRunStep.Installing when _runItems.Count > 0 => Text(Strings.Downloads_BarInstallingCountFormat,
                Math.Min(_runItems.Count(i => i.IsFinished) + 1, _runItems.Count), _runItems.Count),
            ServerRunStep.Installing => Strings.Downloads_BarInstalling,
            ServerRunStep.Starting => Strings.Downloads_BarStartingServer,
            _ => null,
        };
    }

    private void UpdateServerButtons(List<DownloadQueueItemViewModel> unfinished)
    {
        var run = AppServices.ServerRun;
        var any = false;

        foreach (var item in Items)
        {
            var can = WaitsOnServer(item) && run.CanGo(item.InstallPath);
            item.CanStopServer = can;
            any |= can;
        }

        CanStopServerForUpdates = any && unfinished.Count > 0;
    }

    [RelayCommand]
    private async Task StopServerForUpdatesAsync()
    {
        if (Items.FirstOrDefault(i => i.CanStopServer) is { } item) await AppServices.ServerRun.GoAsync(item.InstallPath);
    }

    //
    // Every failed or cancelled item back on the queue, oldest first.
    //
    // Worth having as well as the per-card button because of how these actually fail: a mod list
    // apply queues dozens at once, and one flaky spell on The Forge takes out a run of them
    // together. Clicking Retry fourteen times is the same work with more chances to miss one.
    //
    public void RetryFailed()
    {
        foreach (var item in Items.Where(i => i.CanRetry).ToList()) item.RetryCommand.Execute(null);

        UpdateSummary();
    }

    // Whether anything is sitting there retryable, so the button can stay out of the way otherwise.
    public bool HasRetryable => Items.Any(i => i.CanRetry);

    public string RetryLabel
    {
        get
        {
            var failed = Items.Any(i => i.CanRetry && i.Status == DownloadQueueItemStatus.Failed);
            var cancelled = Items.Any(i => i.CanRetry && i.Status == DownloadQueueItemStatus.Cancelled);
            return failed && cancelled ? Strings.Downloads_RetryFailedAndCancelled
                : cancelled ? Strings.Downloads_RetryCancelled
                : Strings.Downloads_RetryFailed;
        }
    }

    // Removes every Completed/Failed/Cancelled card from the list; queued/in-progress items are left alone.
    public void ClearFinished()
    {
        for (var i = Items.Count - 1; i >= 0; i--)
        {
            if (!Items[i].IsFinished) continue;

            Items[i].PropertyChanged -= OnItemChanged;
            Items.RemoveAt(i);
        }

        UpdateSummary();
    }

    //
    // OPEN-12 F7: the queue runs in three stages rather than one item start to finish.
    //
    //   1. Prepare - one item at a time, in the order queued: the version is looked up and the
    //      Fika and dependency questions asked. Questions stay one at a time and in order.
    //   2. Download - up to MaxDownloads at once, each retried after a dropped connection and
    //      resumed from where it broke off when the server allows it.
    //   3. Install - one at a time, in the order queued: installs write into the same folders,
    //      so they never overlap. A missing dependency an item pulls in installs ahead of it; an
    //      addon queued behind its mod still lands behind it.
    //
    // So a mod list of forty downloads three at a time while the first ones install, where it used
    // to download and install one after another. Ported from SSPTMM's queue, without its archive
    // cache (F6 not taken): each archive is a one-off file, deleted once it is installed.
    //
    private const int MaxDownloads = 3;
    private readonly SemaphoreSlim _downloadSlots = new(MaxDownloads);

    private readonly Channel<InstallTurn> _installs = Channel.CreateUnbounded<InstallTurn>();

    //
    // One item's turn to install: the attempt it belongs to (its token) and that attempt's archive.
    // Carried together because a retry starts a NEW attempt on the same item - a turn left in the
    // channel by the attempt it replaced must not install the old archive.
    //
    private sealed record InstallTurn(DownloadQueueItemViewModel Item, CancellationToken Token, ModVersion Version, Task<string> Archive);

    // Turns held back until the missing dependencies their item pulled in have taken theirs.
    private readonly Dictionary<DownloadQueueItemViewModel, InstallTurn> _heldTurns = [];

    private void TakeTurn(InstallTurn turn)
    {
        if (turn.Item.InstallsFirst.Any(d => d.InstallsBefore is not null))
        {
            _heldTurns[turn.Item] = turn;
            return;
        }

        _installs.Writer.TryWrite(turn);
    }

    private void PreparedDependency(DownloadQueueItemViewModel item)
    {
        if (item.InstallsBefore is not { } waiting) return;
        item.InstallsBefore = null;

        if (waiting.InstallsFirst.Any(d => d.InstallsBefore is not null) || !_heldTurns.Remove(waiting, out var turn)) return;
        _installs.Writer.TryWrite(turn);
    }

    // Stage 1, for the whole session. Nothing that goes wrong with one item stops the queue.
    private async Task PrepareLoopAsync()
    {
        await foreach (var item in _channel.Reader.ReadAllAsync())
        {
            try
            {
                await PrepareAsync(item);
            }
            catch (Exception ex)
            {
                AppLog.Error("Downloads", $"preparing {item.ModName} failed", ex);
                Settle(item, item.Token, ex);
            }
            finally
            {
                PreparedDependency(item);
            }
        }
    }

    // Stage 3, likewise.
    private async Task InstallLoopAsync()
    {
        await foreach (var turn in _installs.Reader.ReadAllAsync())
        {
            try
            {
                await InstallTurnAsync(turn);
            }
            catch (Exception ex)
            {
                AppLog.Error("Downloads", $"installing {turn.Item.ModName} failed", ex);
                Settle(turn.Item, turn.Token, ex);
            }
        }
    }

    private async Task PrepareAsync(DownloadQueueItemViewModel item)
    {
        // Cancelled while it sat in the queue behind something else.
        if (item.Status == DownloadQueueItemStatus.Cancelled || item.Token.IsCancellationRequested)
        {
            item.Status = DownloadQueueItemStatus.Cancelled;
            item.StatusMessage = Strings.Downloads_CancelledBeforeStart;
            return;
        }

        // Already under way: an item cancelled while waiting and then retried is in the queue twice,
        // and the second time round is not a second attempt.
        var token = item.Token;
        if (item.Status != DownloadQueueItemStatus.Pending || item.PreparedFor == token) return;
        item.PreparedFor = token;

        //
        // Cancel says so at once - while the item waits for a download slot or its turn to install -
        // rather than when the installs reach it. An install under way finishes placing files first,
        // so that one settles when it is done.
        //
        token.Register(() =>
        {
            if (item.Status != DownloadQueueItemStatus.Installing)
                Settle(item, token, new OperationCanceledException(token));
        });

        try
        {
            item.Status = DownloadQueueItemStatus.Downloading;
            item.StatusMessage = Strings.Downloads_ResolvingLink;

            var version = await item.ResolveVersionAsync();

            // Retried since: the new attempt is the one that goes on.
            if (token != item.Token) return;

            var sptVersion = AppServices.SptEnvironment.InstalledVersion;
            if (version is not null && SptBuilds.Pick(version, sptVersion) is { } build)
            {
                version = version.With(build);
                item.TotalBytes = version.ContentLength;
                AppLog.Info("Downloads", $"{item.ModName} {item.VersionLabel}: build {build.Id} ({build.SptVersionConstraint}) for SPT {sptVersion}, of {version.Builds!.Count}");
            }

            if (version?.Link is null)
            {
                Fail(item, Text(Strings.Downloads_NoLinkFormat, item.ModName, item.VersionLabel));
                return;
            }

            item.TotalBytes ??= version.ContentLength;
            item.Version = version;

            token.ThrowIfCancellationRequested();

            //
            // A version sp-mod marks as not working with Fika, on an install that runs Fika (OPEN-12
            // F17): asked before anything is downloaded. Asked, never refused - the mark is the
            // author's word - and No leaves this one out, nothing else.
            //
            if (!item.Asked
                && FikaInstall.IsIncompatible(version.FikaCompatibility)
                && await RunsFikaAsync(item.InstallPath)
                && !ConfirmNotForFika(item))
            {
                item.Status = DownloadQueueItemStatus.Cancelled;
                item.Progress = 0;
                item.StatusMessage = Text(Strings.Downloads_FikaDeclinedFormat, item.ModName, item.VersionLabel);
                AppLog.Info("Downloads", $"{item.ModName} {item.VersionLabel}: not for Fika, left out");
                return;
            }

            //
            // OPEN-23 S4: a version that would stop another installed mod loading - its own files ask
            // for a range this version is outside. Asked, never refused, default No; No leaves this one
            // out. Only for an install, and only for mods (an addon is no one's dependency).
            //
            if (!item.Asked && !item.DownloadOnly && !item.IsAddon && version.Version is { Length: > 0 } newVersion)
            {
                var broken = (await WouldBreakAsync(item, newVersion))
                    .Where(b => b.Dependent.ModId is not { } id || !UpdatesWithIt(item, id))
                    .ToList();
                if (broken.Count > 0 && !ConfirmBreaks(item, newVersion, broken))
                {
                    item.Status = DownloadQueueItemStatus.Cancelled;
                    item.Progress = 0;
                    item.StatusMessage = Text(Strings.Downloads_BreaksDeclinedFormat, item.ModName, item.VersionLabel);
                    AppLog.Info("Downloads", $"{item.ModName} {item.VersionLabel}: would break {string.Join(", ", broken.Select(b => b.Dependent.Name))}, left out");
                    return;
                }
            }

            // Checked before this item's own download starts; an accepted missing dependency
            // installs ahead of it.
            if (item.CheckDependencies && !item.Asked)
            {
                item.StatusMessage = Strings.Downloads_CheckingDependencies;
                await CheckDependenciesAsync(item, version, token);
            }

            token.ThrowIfCancellationRequested();
            if (token != item.Token) return;

            //
            // Monitor mode keeps the archive instead of installing it, so it never takes an install
            // turn. It takes a download slot like any other download, and runs beside this loop so
            // the items queued after it are not held up.
            //
            item.Asked = true;

            if (item.DownloadOnly)
            {
                item.StatusMessage = Strings.Downloads_WaitingToDownload;
                _ = SaveArchiveAsync(item, version, token);
                return;
            }

            TakeTurn(new InstallTurn(item, token, version, FetchArchiveAsync(item, version, token)));
        }
        catch (Exception ex)
        {
            // An attempt a retry has replaced says nothing: the card is the new attempt's now.
            Settle(item, token, ex);
        }
    }

    // Stage 2: this item's archive, downloaded to a one-off file. Settles the card itself on failure.
    private async Task<string> FetchArchiveAsync(DownloadQueueItemViewModel item, ModVersion version, CancellationToken token)
    {
        var path = item.ArchivePath ??= QueueArchives.NewPath(item.InstallPath);
        var part = path + ".part";
        var slot = false;

        try
        {
            if (File.Exists(path))
            {
                await WaitToStartAsync(item, token);
            }
            else
            {
                item.StatusMessage = Strings.Downloads_WaitingToDownload;
                await _downloadSlots.WaitAsync(token);
                slot = true;
                await WaitToStartAsync(item, token);

                var progress = new Progress<double>(p => item.Progress = p);
                var downloading = ModInstallWording.Describe(
                    new ModInstallProgress(ModInstallStage.Downloading, item.ModName, version.Version));

                item.StatusMessage = downloading;
                await AppServices.Downloads.DownloadRetryingAsync(version.Link!, part, progress,
                    Retrying(item, token, downloading), token, resumable: true, pause: _transfers,
                    resumeExisting: File.Exists(part));
                File.Move(part, path, overwrite: true);
            }
        }
        catch (Exception ex)
        {
            QueueArchives.Delete(path);
            QueueArchives.Delete(part);
            QueueArchives.Delete(ModDownloadService.ValidatorPathFor(part));

            // Said now, not when the installs reach this item.
            Settle(item, token, ex);
            throw;
        }
        finally
        {
            if (slot) _downloadSlots.Release();
        }

        var unpacked = await Task.Run(() => ArchiveLayout.UnpackedSize(path));
        if (token == item.Token) item.UnpackedBytes = unpacked;

        // Downloaded; the install is one at a time, in the order queued.
        if (token == item.Token && !item.IsFinished)
        {
            item.Progress = 1.0;
            item.StatusMessage = Strings.Downloads_WaitingToInstall;
        }

        return path;
    }

    // The card's line while a download waits to try again, and back to <paramref name="working"/> once it does.
    private static Progress<DownloadRetry> Retrying(DownloadQueueItemViewModel item, CancellationToken token, string working) =>
        new(retry =>
        {
            if (token != item.Token || item.IsFinished) return;

            if (retry.State == DownloadRetryState.Retrying)
                AppLog.Info("Downloads", $"{item.ModName} {item.VersionLabel}: attempt {retry.Attempt} failed ({retry.Cause}, {retry.Host}) - trying again in {retry.Wait.TotalSeconds:F0}s");

            item.IsTransferPaused = retry.State == DownloadRetryState.Paused;
            item.StatusMessage = DownloadProblems.Waiting(retry) ?? working;
        });

    // Stage 3.
    private async Task InstallTurnAsync(InstallTurn turn)
    {
        var item = turn.Item;

        string archive;
        try
        {
            archive = await turn.Archive;
        }
        catch (Exception)
        {
            // Its download failed or was cancelled, and said so on the card already.
            return;
        }

        try
        {
            // Cancelled while it waited, or retried since: the archive is let go, nothing installed.
            if (turn.Token != item.Token || item.IsFinished || turn.Token.IsCancellationRequested)
            {
                if (turn.Token == item.Token && !item.IsFinished) Settle(item, turn.Token, new OperationCanceledException(turn.Token));
                return;
            }

            // Core reports which stage it is in; every phase past the download (removing the previous
            // version, extracting, copying files) is bucketed under Installing.
            var placing = false;
            var status = new Progress<ModInstallProgress>(p =>
            {
                if (!placing) return;
                item.StatusMessage = ModInstallWording.Describe(p);
                item.Status = DownloadQueueItemStatus.Installing;
            });

            while (true)
            {
                await WaitForSptAsync(item, turn.Token);

                item.Status = DownloadQueueItemStatus.Installing;
                placing = true;

                try
                {
                    var previous = AppServices.InstallManifest.Snapshot().Mods
                        .FirstOrDefault(r => r.ModId == item.Target.Id && r.IsAddon == item.Target.IsAddon)?.Version;

                    var result = await InstallGate.RunAsync(
                        InstallWork.Install,
                        item.ModName,
                        () => AppServices.ModInstall.InstallAsync(
                            item.Target, turn.Version, item.InstallPath, status, null, turn.Token, downloadedArchive: archive,
                            chooseEdition: item.CanAskEdition ? (question, ct) => EditionPrompt.AskAsync(item, question, ct) : null),
                        holder => item.StatusMessage = ModInstallWording.Waiting(holder),
                        turn.Token);

                    Installed(item, result);
                    AppServices.ListFollower.Note(item, previous, result.Record);
                    break;
                }
                catch (ModInstallException ex) when (ex.Reason == ModInstallFailure.InstallInUse && !turn.Token.IsCancellationRequested && turn.Token == item.Token)
                {
                    placing = false;
                    if (!item.NeedsServerDown && ex.Running.Any(IsServerExe))
                    {
                        item.NeedsServerDown = true;
                        AppLog.Info("Downloads", $"{item.ModName} {item.VersionLabel}: has files the server reads; waiting for the server to close");
                    }
                    else
                    {
                        AppLog.Info("Downloads", $"{item.ModName} {item.VersionLabel}: SPT started before the install placed anything; waiting again");
                    }

                    item.Status = DownloadQueueItemStatus.Downloading;
                }
            }
        }
        catch (Exception ex)
        {
            Settle(item, turn.Token, ex);
        }
        finally
        {
            QueueArchives.Delete(archive);
        }
    }

    //
    // OPEN-67: the archive is kept while SPT runs from the install, and installed once it has gone.
    //
    private async Task WaitForSptAsync(DownloadQueueItemViewModel item, CancellationToken token)
    {
        var waiting = new Progress<IReadOnlyList<string>>(running =>
        {
            if (token != item.Token || item.IsFinished) return;

            if (!item.IsWaitingForSpt)
                AppLog.Info("Downloads", $"{item.ModName} {item.VersionLabel}: waiting for {string.Join(", ", running)} to close before installing");

            item.WaitingFor = running;
            item.IsWaitingForSpt = true;
            item.Progress = 1.0;
            item.StatusMessage = Text(Strings.Downloads_WaitingForSptFormat, TextLists.Join(running));
            UpdateSummary();
            AppServices.ServerRun.ItemWaiting(item.InstallPath, running);
        });

        var waited = await ModInstallService.WaitUntilNotInUseAsync(item.InstallPath, waiting, token, gameOnly: !item.NeedsServerDown);
        item.WaitingFor = [];
        if (!waited) return;

        AppLog.Info("Downloads", $"{item.ModName} {item.VersionLabel}: SPT has closed, installing");
        item.IsWaitingForSpt = false;
    }

    private void Installed(DownloadQueueItemViewModel item, ModInstallResult result)
    {
        item.Status = DownloadQueueItemStatus.Completed;
        item.Progress = 1.0;

        // An update that changed one of the mod's own config files says so here rather than
        // leaving the user to find out in game - see ConfigUpdateWording.
        var configs = result.Configs is { } report ? ConfigUpdateWording.Summary(report) : null;

        var installed = Text(Strings.Downloads_InstalledFormat, item.ModName, item.VersionLabel);
        var notChecked = item.DependenciesNotChecked is { } why ? Text(Strings.Downloads_DependenciesNotCheckedFormat, why) : null;

        //
        // What the install deliberately didn't do is said on the card (D5): SPT's own files it left
        // alone and any that would have landed on this app's own files - named one per line in the
        // tooltip - and originals it kept to put back later (D22).
        //
        var skippedSpt = result.SkippedProtected ?? [];
        var skippedApp = result.SkippedAppFolder ?? [];
        var skipped = skippedSpt.Concat(skippedApp).ToList();
        var keptSpt = skippedSpt.Count > 0 ? Strings.Downloads_KeptSptFiles(skippedSpt.Count, skippedSpt.Count) : null;
        var keptApp = skippedApp.Count > 0 ? Strings.Downloads_KeptAppFiles(skippedApp.Count, skippedApp.Count) : null;
        var keptOriginals = result.OriginalsKept > 0
            ? Strings.Downloads_KeptOriginals(result.OriginalsKept, result.OriginalsKept)
            : null;

        var keptSettings = result.KeptSettings.Count > 0
            ? Strings.Downloads_KeptSettings(result.KeptSettings.Count, result.KeptSettings.Count)
            : null;

        // OPEN-50: the mod was disabled before this install.
        var disabled = result.SetAsideAgain switch
        {
            true => Strings.Downloads_StillDisabled,
            false => Strings.Downloads_NotDisabledAgain,
            null => null,
        };

        var leftBehind = result.PreviousLeftBehind.Count > 0
            ? Strings.Downloads_PreviousLeftBehind(result.PreviousLeftBehind.Count, result.PreviousLeftBehind.Count)
            : null;
        var changedOut = result.ChangedMovedOut.Count switch
        {
            0 => null,
            var count when result.PreviousHeld => Strings.Downloads_ChangedMovedOut(count, count),
            var count => Strings.Downloads_ChangedDeleted(count, count),
        };
        var changedLeft = result.ChangedLeft.Count > 0
            ? Strings.Installed_RemovedKeptChanged(result.ChangedLeft.Count, result.ChangedLeft.Count)
            : null;

        item.StatusMessage = string.Join(
            Strings.Common_SentenceSeparator,
            new[] { installed, notChecked, leftBehind, disabled, configs, changedOut, changedLeft, keptSpt, keptApp, keptSettings, keptOriginals }.Where(s => !string.IsNullOrEmpty(s)));
        var named = skipped.Concat(result.KeptSettings).Concat(result.PreviousLeftBehind).Concat(result.ChangedMovedOut).Concat(result.ChangedLeft).ToList();
        item.StatusDetail = named.Count > 0
            ? string.Join(Environment.NewLine, new[] { item.StatusMessage, "" }.Concat(named))
            : null;
        if (SamePath(item.InstallPath, AppServices.SptEnvironment.InstallPath)) _installedThisRun.Add(result.Record);
        ItemInstalled?.Invoke(this, EventArgs.Empty);
    }

    //
    // OPEN-96: once the queue empties, one offer to put back what a profile clean kept for the mods it
    // installed, found by the GUIDs of their server folders.
    //
    private async void OfferKeptContent()
    {
        if (_installedThisRun.Count == 0) return;

        var records = _installedThisRun.ToList();
        _installedThisRun.Clear();
        try
        {
            await (await ProfileKeptOffer.ForModsAsync(records.Select(r => r.Guid), records.SelectMany(r => r.Folders))).OfferInWindowAsync();
        }
        catch (Exception ex)
        {
            AppLog.Warn("Profiles", $"kept content offer after installs failed: {ex.Message}");
        }
    }

    private static bool SamePath(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b)
        && string.Equals(System.IO.Path.GetFullPath(a).TrimEnd('\\', '/'), System.IO.Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    //
    // How any stage ends an item that didn't succeed - only for the attempt it belongs to, and only
    // once: an attempt a retry has replaced, or an item already settled, says nothing.
    //
    private static void Settle(DownloadQueueItemViewModel item, CancellationToken token, Exception ex)
    {
        if (token != item.Token || item.IsFinished) return;

        switch (ex)
        {
            case OperationCanceledException when token.IsCancellationRequested:
                item.Status = DownloadQueueItemStatus.Cancelled;
                item.Progress = 0;
                item.StatusMessage = Text(Strings.Downloads_CancelledItemFormat, item.ModName, item.VersionLabel);
                break;
            case SpModApiException { StatusCode: var status } and not SpModApiRateLimitedException when DownloadRetryPolicy.IsServerSide(status):
                Fail(item, DownloadProblems.Failed(status, spMod: true, host: null), ex);
                break;
            case SpModApiException or HttpRequestException or HttpIOException:
                Fail(item, ApiProblems.Describe(ex), ex);
                break;
            case ModInstallException problem:
                // ModInstallService refused or gave up part way; ModInstallProblems words it.
                Fail(item, ModInstallProblems.Describe(problem), ex);
                break;
            case InvalidOperationException:
                // Anything else that reached here already carries a readable message of its own.
                Fail(item, ex.Message, ex);
                break;
            default:
                Fail(item, Text(Strings.Downloads_UnexpectedFormat, ex.Message), ex, unexpected: true);
                break;
        }
    }

    //
    // Marks the card failed and writes the same reason to the log - the card was the only place it
    // ever showed, so a failure on a user's PC left the log ending mid-install. The line carries the
    // card's sentence and the exception's type and message; an unexpected one gets its stack trace.
    //
    // Whether the install runs Fika, remembered for a minute: a mod list queues dozens of items, and
    // each would otherwise scan the install again.
    private (string Install, bool Runs, DateTime At)? _fika;

    private async Task<bool> RunsFikaAsync(string installPath)
    {
        if (_fika is { } known
            && string.Equals(known.Install, installPath, StringComparison.OrdinalIgnoreCase)
            && DateTime.UtcNow - known.At < TimeSpan.FromMinutes(1))
        {
            return known.Runs;
        }

        var runs = await Task.Run(() => FikaInstall.IsPresent(InstalledScan.Run(installPath)));
        _fika = (installPath, runs, DateTime.UtcNow);
        return runs;
    }

    // The installed mods, grouped as cards, remembered for a minute for the same reason as _fika.
    private (string Install, List<SolverMod> Mods, DateTime At)? _solverMods;

    private async Task<IReadOnlyList<DependencyRequirement>> WouldBreakAsync(DownloadQueueItemViewModel item, string newVersion)
    {
        try
        {
            if (_solverMods is not { } known
                || !string.Equals(known.Install, item.InstallPath, StringComparison.OrdinalIgnoreCase)
                || DateTime.UtcNow - known.At >= TimeSpan.FromMinutes(1))
            {
                var (cards, _) = await ModConflicts.ScanAsync(item.InstallPath);
                _solverMods = known = (item.InstallPath, DependencyVersions.ToSolverMods(cards), DateTime.UtcNow);
            }

            return DependencyVersionSolver.WouldBreak(known.Mods, item.Target.Id, item.Target.Guid, newVersion);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("Downloads", $"couldn't check what {item.ModName} {newVersion} would break: {ex.Message}");
            return [];
        }
    }

    // OPEN-58: a mod queued to update together with this one, and not failed or cancelled.
    private bool UpdatesWithIt(DownloadQueueItemViewModel item, int modId) =>
        item.UpdatesWith.Contains(modId)
        && Items.Any(i => i is { IsAddon: false, Status: not (DownloadQueueItemStatus.Failed or DownloadQueueItemStatus.Cancelled) }
            && i.Target.Id == modId);

    // Marks each of these queued updates as going together with the others.
    public static void MarkTogether(IReadOnlyCollection<DownloadQueueItemViewModel> items)
    {
        var ids = items.Where(i => !i.IsAddon).Select(i => i.Target.Id).ToHashSet();
        foreach (var item in items.Where(i => !i.IsAddon)) item.UpdatesWith = ids.Where(id => id != item.Target.Id).ToHashSet();
    }

    private static bool ConfirmBreaks(DownloadQueueItemViewModel item, string newVersion, IReadOnlyList<DependencyRequirement> broken)
    {
        var versions = AppServices.ModCache.AllMods.FirstOrDefault(m => m.Id == item.Target.Id)?.Versions;
        var lines = broken
            .Select(b => Text(Strings.Downloads_BreaksLineFormat, b.Dependent.Name,
                RangeWording.Describe(b.Range!, newVersion, versions) switch
                {
                    (var v, RangeWordingKind.UpTo) => Text(Strings.Dependencies_VersionNeedsUpToFormat, v),
                    (var v, RangeWordingKind.AtLeast) => Text(Strings.Dependencies_VersionNeedsAtLeastFormat, v),
                    var (v, _) => Text(Strings.Dependencies_VersionNeedsFormat, v),
                }))
            .Distinct();

        return AskWindow.Show(new AskRequest
        {
            Title = Strings.Downloads_BreaksTitle,
            Lead = Text(Strings.Downloads_BreaksLeadFormat, item.ModName, newVersion),
            Sections = [new(null, [.. lines])],
            Detail = [Text(Strings.Downloads_BreaksDetailFormat, item.ModName)],
            First = Strings.Downloads_InstallAnyway,
            Default = AskChoice.Cancel,
        }) == AskChoice.First;
    }

    // Defaults to No, like the SPT question (SptCompatibility).
    private static bool ConfirmNotForFika(DownloadQueueItemViewModel item) =>
        AskWindow.Show(new AskRequest
        {
            Title = Strings.Downloads_NotForFikaTitle,
            Lead = Text(Strings.Downloads_FikaLeadFormat, item.ModName, item.VersionLabel),
            Detail = [Strings.Downloads_FikaDetail],
            First = item.DownloadOnly ? Strings.Downloads_DownloadAnyway : Strings.Downloads_InstallAnyway,
            Default = AskChoice.Cancel,
        }) == AskChoice.First;

    private static void Fail(DownloadQueueItemViewModel item, string message, Exception? ex = null, bool unexpected = false)
    {
        item.Failure = ex;
        item.Status = DownloadQueueItemStatus.Failed;
        item.StatusMessage = message;

        if (unexpected) AppLog.Error("Downloads", $"{item.ModName} {item.VersionLabel} failed: {message}", ex);
        else if (ex is null) AppLog.Warn("Downloads", $"{item.ModName} {item.VersionLabel} failed: {message}");
        else AppLog.Warn("Downloads", $"{item.ModName} {item.VersionLabel} failed: {message} ({ex.GetType().Name}: {ex.Message})");
    }

    //
    // Monitor mode's branch: the same download, saved to the user's folder instead of installed.
    // Nothing in the SPT install is touched, so there is no running-SPT check and no ItemInstalled -
    // what is on disk has not changed.
    //
    private async Task SaveArchiveAsync(DownloadQueueItemViewModel item, ModVersion version, CancellationToken token)
    {
        var slot = false;
        try
        {
            await _downloadSlots.WaitAsync(token);
            slot = true;
            await WaitToStartAsync(item, token);

            await SaveArchiveCoreAsync(item, version, _transfers, token);
        }
        catch (Exception ex)
        {
            Settle(item, token, ex);
        }
        finally
        {
            if (slot) _downloadSlots.Release();
        }
    }

    private static async Task SaveArchiveCoreAsync(DownloadQueueItemViewModel item, ModVersion version, DownloadPause pause, CancellationToken token)
    {
        var folder = DownloadFolders.Resolve(new SettingsService().Load().Monitor.DownloadFolder);

        item.Status = DownloadQueueItemStatus.Downloading;
        var saving = Text(Strings.Downloads_SavingToFormat, folder);
        item.StatusMessage = saving;

        var downloadProgress = new Progress<double>(p => item.Progress = p);
        item.ArchivePath ??= ModArchiveService.NewPartPath(folder, item.DownloadSubfolder);

        var target = item.Target.Edition is null
            && AppServices.InstallManifest.Snapshot().Mods.FirstOrDefault(item.Target.Matches)?.Edition is { } stored
                ? item.Target with { Edition = stored }
                : item.Target;

        var result = await AppServices.ModArchive.SaveArchiveAsync(
            target, version, folder, item.InstallPath, item.DownloadSubfolder, downloadProgress, token,
            Retrying(item, token, saving), pause, item.ArchivePath);

        if (token != item.Token || item.IsFinished) return;

        item.Status = DownloadQueueItemStatus.Completed;
        item.Progress = 1.0;
        item.SavedPath = result.Record.ArchivePath;

        var saved = Text(
            result.Record.Unrecognised ? Strings.Downloads_SavedUnrecognisedFormat : Strings.Downloads_SavedFormat,
            item.ModName,
            item.VersionLabel,
            result.Record.ArchivePath);

        var notChecked = item.DependenciesNotChecked is { } why ? Text(Strings.Downloads_DependenciesNotCheckedFormat, why) : null;
        item.StatusMessage = string.Join(
            Strings.Common_SentenceSeparator,
            new[] { saved, notChecked, ReplacesConfigs(result.Record, item.InstallPath) ? Strings.Downloads_SavedConfigsNote : null }
                .Where(s => !string.IsNullOrEmpty(s)));
    }

    //
    // §8: config protection only runs on an install this app does. Said when the archive carries a
    // server config file that is already on disk - an update the user will be copying over their
    // own settings - and not for a first download, where there is nothing of theirs to lose.
    //
    private static bool ReplacesConfigs(DownloadedModRecord download, string installPath) =>
        download.ExpectedFiles.Any(f =>
            ModConfigFiles.IsServerModConfig(f.Path)
            && File.Exists(Path.Combine(installPath, f.Path.Replace('/', Path.DirectorySeparatorChar))));

    // Resolves item's full dependency tree for the version being installed, cross-references it against
    // a fresh disk scan + catalog match, and offers to queue anything missing via one
    // ReadModPageConfirmationWindow listing every missing mod. Anything queued is registered as a
    // dependency of <paramref name="item"/>, so cancelling it cancels them too. Best-effort: a
    // failed lookup silently skips the check rather than failing the queued item.
    private async Task CheckDependenciesAsync(DownloadQueueItemViewModel item, ModVersion version, CancellationToken token)
    {
        var target = item.Target;
        var installPath = item.InstallPath;

        var sptVersion = AppServices.SptEnvironment.InstalledVersion;
        if (string.IsNullOrWhiteSpace(sptVersion) || DependencyQuestion.For(target, version.Version) is not { } wanted) return;

        // Both endpoints resolve to ordinary mods, so everything below this point is identical for an
        // addon - what an addon requires is mods, not other addons. An addon's parent is deliberately
        // not part of this: it isn't returned here, and it's handled where the addon is offered instead.
        var needed = await AskSpModAsync(item, wanted, token, api =>
            _dependencies.NeededByAsync(api, wanted, WaitingBehind(item), sptVersion, token));
        if (needed is null || needed.Count == 0) return;

        token.ThrowIfCancellationRequested();

        // Fresh disk scan each time so it reflects whatever was just installed in this same batch.
        await AppServices.ModCache.EnsureLoadedAsync(token);
        var catalog = AppServices.ModCache.AllMods;
        var addons = AppServices.Addons.AllAddons;
        var installedMatches = await Task.Run(() => InstalledModCardViewModel.BuildFrom(
            InstalledScan.Run(installPath), catalog, sptVersion, AppServices.InstallManifest.Snapshot().Mods, addons));

        // Every dependency node is a mod, so addon cards - whose ModId is an addon id - are left
        // out of both sets rather than being compared against mod ids.
        var installedIds = installedMatches.Where(m => m is { IsAddon: false, ModId: not null })
            .Select(m => m.ModId!.Value).ToHashSet();
        var installedGuids = installedMatches.Where(m => m.Guid is not null)
            .Select(m => m.Guid!).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Guards against two mods sharing a dependency both queuing the same download twice. Only a
        // card still waiting or running counts: a finished one is either on disk (the scan above
        // finds it) or isn't - removed since, failed, cancelled, or only downloaded in Monitor mode -
        // and is offered again.
        var queuedIds = Items
            .Where(i => !i.IsFinished && !i.Target.IsAddon && (!i.DownloadOnly || item.DownloadOnly))
            .Select(i => i.Target.Id)
            .ToHashSet();

        bool IsMissing(int id, string? guid) =>
            !installedIds.Contains(id) && !queuedIds.Contains(id) && (guid is null || !installedGuids.Contains(guid));

        if (!needed.Any(n => IsMissing(n.ModId, n.Guid))) return;

        if (await AskSpModAsync(item, wanted, token, api => _dependencies.TreeAsync(api, wanted, sptVersion, token)) is not { } nodes) return;

        var missing = QueuedDependencies.Flatten(nodes)
            .Where(n => n.LatestCompatibleVersion is not null && IsMissing(n.Id, n.Guid))
            .GroupBy(n => n.Id)
            .Select(g => g.First())
            .ToList();

        if (missing.Count == 0) return;

        token.ThrowIfCancellationRequested();

        // Prefer each cached catalog Mod when available; fall back to a minimal Mod built from
        // the dependency node's own fields.
        var depDetails = missing
            .Select(dep => (
                Dep: dep,
                Mod: AppServices.ModCache.AllMods.FirstOrDefault(m => m.Id == dep.Id)
                    ?? new Mod { Id = dep.Id, Guid = dep.Guid, Name = dep.Name, Slug = dep.Slug }))
            .ToList();

        // One gate covering every missing dependency at once: each mod's page must be opened
        // before Continue unlocks, replacing what was previously a separate Yes/No prompt plus a
        // per-dependency read-page confirmation.
        var links = depDetails
            .Select(d => new ModPageLink(
                d.Mod.Name ?? d.Dep.Name ?? Text(Strings.Downloads_UnnamedModFormat, d.Dep.Id),
                d.Mod.DetailUrl))
            .ToList();
        if (!ReadModPageConfirmationWindow.ConfirmAll(links)) return;

        token.ThrowIfCancellationRequested();

        foreach (var (dep, depMod) in depDetails)
        {
            // LatestCompatibleVersion already has the Link/ContentLength needed; no further lookup required.
            var depVersion = new ModVersion
            {
                Id = dep.LatestCompatibleVersion!.Id,
                Version = dep.LatestCompatibleVersion.Version,
                Link = dep.LatestCompatibleVersion.Link,
                ContentLength = dep.LatestCompatibleVersion.ContentLength,
                FikaCompatibility = dep.LatestCompatibleVersion.FikaCompatibility,
            };

            var dependency = Enqueue(
                InstallTarget.For(depMod),
                depVersion.Version ?? Strings.Common_Unknown,
                installPath,
                () => Task.FromResult<ModVersion?>(depVersion),
                checkDependencies: false,
                dependencyOf: item);
            dependency.InstallsBefore = item;
            item.InstallsFirst.Add(dependency);
        }
    }

    private readonly QueuedDependencies _dependencies = new();

    // The versions still to be checked after this one, by the label on their cards.
    private IEnumerable<DependencyQuestion> WaitingBehind(DownloadQueueItemViewModel item) =>
        Items
            .Where(i => i != item && i is { Status: DownloadQueueItemStatus.Pending, CheckDependencies: true, Asked: false })
            .Select(i => DependencyQuestion.For(i.Target, i.VersionLabel))
            .OfType<DependencyQuestion>()
            .ToList();

    // Null when sp-mod couldn't be asked; the finished card then says so.
    private static async Task<T?> AskSpModAsync<T>(
        DownloadQueueItemViewModel item, DependencyQuestion wanted, CancellationToken token, Func<ISpModListApi, Task<T>> ask)
        where T : class
    {
        var waiting = new Progress<TimeSpan>(wait =>
        {
            if (token == item.Token && !item.IsFinished)
                item.StatusMessage = Text(Strings.ModLists_SpModWaitFormat, Text(Strings.Downloads_TimeSecondsFormat, Math.Ceiling(wait.TotalSeconds)));
        });

        for (var failures = 0; ; failures++)
        {
            try
            {
                return await ask(new SpModListApi(AppServices.SpModApi, waiting));
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                if (failures == 0 && ex is not SpModApiRateLimitedException && DownloadRetryPolicy.Default.PageDelay(ex, failures, token) is { } wait)
                {
                    AppLog.Info("Dependencies", $"{item.Target.Name} {wanted.Version}: dependency check failed ({ex.Message}); asking again in {wait.TotalSeconds:0}s");
                    await Task.Delay(wait, token);
                    continue;
                }

                AppLog.Warn("Dependencies", $"{item.Target.Name} {wanted.Version}: dependencies not checked: {ex.GetType().Name}: {ex.Message}");
                item.DependenciesNotChecked = ApiProblems.Describe(ex);
                return null;
            }
        }
    }
}
