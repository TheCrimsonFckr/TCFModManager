using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TCFModManager.App.Localization;
using TCFModManager.App.Services;
using TCFModManager.App.Views;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;

namespace TCFModManager.App.ViewModels;

// The stage a DownloadQueueItemViewModel is currently in. Drives its status badge and progress bar rendering.
public enum DownloadQueueItemStatus
{
    Pending,
    Downloading,
    Installing,
    Completed,
    Failed,
    Cancelled,
}

// 
// One entry in AppServices.DownloadQueue's queue - one card in DownloadsPage's list, one mod
// version being installed. Created and owned by DownloadQueueViewModel.Enqueue; holds the data
// and notification surface the queue's worker loop writes into as it processes the item.
// 
public sealed partial class DownloadQueueItemViewModel : LocalizedViewModel
{
    private static string Text(string format, params object?[] values) =>
        LocalizationService.Text(format, values);

    // What is being installed - a catalog mod or an addon attached to one.
    public InstallTarget Target { get; }

    // The version being installed, shown as-is (e.g. "1.4.2"). Display label only; the full ModVersion is resolved lazily via ResolveVersionAsync.
    public string VersionLabel { get; }

    public string ModName => Target.Name;
    public string? Thumbnail => Target.Thumbnail;

    // Distinguishes an addon card from a mod card in the queue, since an addon's name rarely says
    // on its own that it needs a parent mod.
    public bool IsAddon => Target.IsAddon;

    // The install folder, captured at enqueue time rather than re-read later.
    public string InstallPath { get; }

    // Whether the worker should resolve this item's dependency tree and offer to queue anything missing before downloading it. False for items added as a dependency of another queued item.
    public bool CheckDependencies { get; }

    // Why the dependency check before the download couldn't be made, for the finished card; null when it was.
    public string? DependenciesNotChecked { get; set; }

    //
    // Monitor mode: save the archive for the user to install instead of installing it. Fixed when
    // the item is queued, so changing the Options setting doesn't turn a queued install into a
    // download halfway down the list. Dependencies queued behind it take the same value (D4).
    //
    public bool DownloadOnly { get; }

    // A mod list's name, for a list apply's downloads to go into their own subfolder (§9).
    public string? DownloadSubfolder { get; }

    //
    // Where a download-only item's archive was saved, once it has been. Drives Show in folder.
    //
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSavedFile))]
    [NotifyCanExecuteChangedFor(nameof(ShowInFolderCommand))]
    private string? _savedPath;

    public bool HasSavedFile => !string.IsNullOrEmpty(SavedPath);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    [NotifyCanExecuteChangedFor(nameof(RetryCommand))]
    [NotifyCanExecuteChangedFor(nameof(DetailsCommand))]
    private DownloadQueueItemStatus _status = DownloadQueueItemStatus.Pending;

    internal Exception? Failure { get; set; }

    public bool CanReport => Status == DownloadQueueItemStatus.Failed;

    public bool IsFailed => Status == DownloadQueueItemStatus.Failed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TransferredValue))]
    [NotifyPropertyChangedFor(nameof(RateValue))]
    [NotifyPropertyChangedFor(nameof(EtaValue))]
    [NotifyPropertyChangedFor(nameof(HasTransferDetails))]
    private double _progress;

    //
    // The archive's size, when it is known: the catalog carries content_length on a version, and a
    // mod list resolves every version before it queues anything, so a list apply knows the whole
    // size up front. A single Install resolves lazily, so this fills in once the worker gets there.
    //
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TransferredValue))]
    [NotifyPropertyChangedFor(nameof(RateValue))]
    [NotifyPropertyChangedFor(nameof(EtaValue))]
    [NotifyPropertyChangedFor(nameof(HasTransferDetails))]
    private long? _totalBytes;

    // Read from the archive once it has downloaded; sp-mod gives no unpacked size.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UnpackedValue))]
    [NotifyPropertyChangedFor(nameof(HasTransferDetails))]
    private long? _unpackedBytes;

    // Runs for the download stage only, which is the only stage with a measurable rate.
    private readonly Stopwatch _downloading = new();

    // OPEN-52 N14: stopped by Pause part way through the transfer.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RateValue))]
    [NotifyPropertyChangedFor(nameof(EtaValue))]
    private bool _isTransferPaused;

    partial void OnIsTransferPausedChanged(bool value) => _samples.Clear();

    // OPEN-67: downloaded, the install held until SPT stops running from the install.
    [ObservableProperty]
    private bool _isWaitingForSpt;

    // OPEN-87 Part A: what it waits on, and whether this version (or the one it replaces) has files
    // the server reads, so the server has to be down too (A-Q7).
    internal IReadOnlyList<string> WaitingFor { get; set; } = [];

    internal bool NeedsServerDown { get; set; }

    [ObservableProperty]
    private bool _canStopServer;

    [RelayCommand]
    private Task StopServerAsync() => AppServices.ServerRun.GoAsync(InstallPath);

    //
    // Recent progress, as (when, how many bytes had arrived) - the rate and the estimate are both
    // measured across this window rather than from the start of the download.
    //
    // A since-the-start average is anchored to whatever the first seconds looked like and takes as
    // long as the download itself to forget them: a transfer that begins slowly and then comes up to
    // speed reads low for an hour, and a stall halfway through never fully washes out. Over the
    // couple of minutes a mod archive takes that hardly shows; over the 5.5 GB one that prompted
    // this, it is the difference between a useful estimate and a decorative one.
    //
    private readonly Queue<(TimeSpan At, double Bytes)> _samples = new();

    // Long enough to ride out a stalled second, short enough to notice the line actually changing.
    private const double RateWindowSeconds = 8;

    // Below this there is not enough elapsed time for a rate to mean anything, whatever the numbers
    // say.
    private const double MinimumSampleSeconds = 1.5;

    // One sample per quarter second at most. Progress arrives far faster than that, and an unbounded
    // queue would hold thousands of entries to answer a question two of them can.
    private const double SampleIntervalSeconds = 0.25;

    //
    // The transfer detail, split into one value per box - how much has arrived, how fast, and how
    // long is left. DownloadsPage renders each in its own fixed container so a number changing
    // width can't shift the ones beside it.
    //
    // Rate and time stay blank until there is enough to be honest with: a rate computed off the
    // first fraction of a percent is nonsense, and an estimate that swings between 8 seconds and
    // four minutes is worse than no estimate.
    //

    // Placeholder that holds a box's shape before its number exists.
    private const string NoValue = "\u2014";

    // While downloading or waiting to install, once a size is known; installing and installed, once the unpacked size is.
    public bool HasTransferDetails => Status switch
    {
        DownloadQueueItemStatus.Downloading => TotalBytes is > 0 || UnpackedBytes is not null,
        DownloadQueueItemStatus.Installing or DownloadQueueItemStatus.Completed => UnpackedBytes is not null,
        _ => false,
    };

    public bool HasLiveFigures => Status == DownloadQueueItemStatus.Downloading;

    // "173 of 258.3 MB" - both halves in the same unit, so the pair doesn't switch units partway
    // through and jump.
    public StatFigure TransferredValue =>
        TotalBytes is > 0 and var total ? SizePair(Progress * total, total) : StatFigure.None;

    public StatFigure RateValue =>
        BytesPerSecond is { } rate ? LiveSizeFigure(rate).Within(Strings.Downloads_RateFormat) : StatFigure.None;

    public string EtaValue => BytesPerSecond is > 0 and var rate && RemainingBytes is { } left
        ? Remaining(TimeSpan.FromSeconds(left / rate))
        : NoValue;

    public StatFigure UnpackedValue => UnpackedBytes is { } bytes ? SizeFigure(bytes) : StatFigure.None;


    // What is left to fetch for this item, or null when its size isn't known yet. A pending item
    // hasn't started, so its whole archive is still to come.
    public long? RemainingBytes =>
        IsFinished || TotalBytes is not > 0 ? null : (long)(TotalBytes.Value * (1 - Progress));

    //
    // The rate observed across the recent window, or null while there is not yet enough of one.
    //
    // The gate is elapsed TIME and nothing else. It used to be `Progress > 0.02`, which sounds
    // equivalent and is not: two percent is a fraction of the file, so the wait for a first reading
    // grows with the download. On a 6 MB mod that is 120 KB and instant; on the 5.5 GB archive that
    // prompted this it is 113 MB, which on a domestic line is minutes of Speed and Time left sitting
    // at a dash on the one download where they matter most. What makes a rate honest is having
    // watched for long enough, not having watched a set share of the file.
    //
    public double? BytesPerSecond
    {
        get
        {
            // Progress 1 is a download finished and waiting its turn to install (OPEN-12 F7).
            if (IsTransferPaused || Status != DownloadQueueItemStatus.Downloading || TotalBytes is not > 0 || Progress >= 1) return null;
            if (_samples.Count < 2) return null;

            var oldest = _samples.Peek();
            var newest = _samples.Last();

            var seconds = (newest.At - oldest.At).TotalSeconds;
            var bytes = newest.Bytes - oldest.Bytes;

            return seconds >= MinimumSampleSeconds && bytes > 0 ? bytes / seconds : null;
        }
    }

    //
    // Samples are taken here rather than on a timer: progress is the only thing that knows a byte
    // arrived, and a timer would happily record a flat window as a real measurement.
    //
    partial void OnProgressChanged(double value)
    {
        if (Status != DownloadQueueItemStatus.Downloading || TotalBytes is not > 0) return;

        var at = _downloading.Elapsed;

        if (_samples.Count > 0
            && (at - _samples.Last().At).TotalSeconds < SampleIntervalSeconds)
        {
            return;
        }

        _samples.Enqueue((at, value * TotalBytes.Value));

        // Two are kept whatever their age, so a download that slows to a crawl still reports the
        // crawl instead of dropping back to a dash.
        while (_samples.Count > 2 && (at - _samples.Peek().At).TotalSeconds > RateWindowSeconds)
        {
            _samples.Dequeue();
        }
    }

    public static string SizeLabel(double bytes) => Size(bytes);

    public static string RemainingLabel(TimeSpan left) => Remaining(left);

    // Both halves of "x of y" scaled to the larger one's unit.
    private static StatFigure SizePair(double done, double total)
    {
        var unit = total switch
        {
            >= 1024d * 1024 * 1024 => Strings.Common_UnitGb,
            >= 1024d * 1024 => Strings.Common_UnitMb,
            >= 1024d => Strings.Common_UnitKb,
            _ => Strings.Common_UnitB,
        };
        var (scale, decimals) = LiveScale(total);

        var figure = StatFigure.From(Strings.Downloads_TransferredFormat, done / scale, total / scale, unit);
        return figure.HasNumber
            ? figure with { Number = Fixed(done / scale, decimals), Widest = Fixed(total / scale, decimals) }
            : figure;
    }

    // A size that changes while it is watched: decimals fine enough to see it move, and always the same count of them.
    public static StatFigure LiveSizeFigure(double bytes)
    {
        var figure = SizeFigure(bytes);
        var (scale, decimals) = LiveScale(bytes);
        return figure.HasNumber ? figure with { Number = Fixed(bytes / scale, decimals) } : figure;
    }

    private static (double Scale, string Decimals) LiveScale(double bytes) => bytes switch
    {
        >= 1024d * 1024 * 1024 => (1024d * 1024 * 1024, "0.00"),
        >= 1024d * 1024 => (1024d * 1024, "0.0"),
        >= 1024d => (1024d, "0"),
        _ => (1d, "0"),
    };

    private static string Fixed(double value, string decimals) => value.ToString(decimals, CultureInfo.CurrentCulture);

    // Shared with the Mod footprint page's own sizes, which is why the keys are Common_.
    public static string Size(double bytes) => SizeFigure(bytes).ToString();

    public static StatFigure SizeFigure(double bytes) => StatFigure.From(
        bytes switch
        {
            >= 1024d * 1024 * 1024 => Strings.Common_SizeGbFormat,
            >= 1024d * 1024 => Strings.Common_SizeMbFormat,
            >= 1024d => Strings.Common_SizeKbFormat,
            _ => Strings.Common_SizeBFormat,
        },
        bytes switch
        {
            >= 1024d * 1024 * 1024 => bytes / (1024d * 1024 * 1024),
            >= 1024d * 1024 => bytes / (1024d * 1024),
            >= 1024d => bytes / 1024d,
            _ => bytes,
        });

    private static string Remaining(TimeSpan left) => left switch
    {
        { TotalSeconds: < 10 } => Strings.Downloads_TimeAFewSeconds,
        { TotalMinutes: < 1 } => Text(Strings.Downloads_TimeSecondsFormat, left.TotalSeconds),
        { TotalMinutes: < 60 } => Text(Strings.Downloads_TimeMinutesFormat, left.TotalMinutes),
        _ => Text(Strings.Downloads_TimeHoursFormat, left.TotalHours),
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FailureText))]
    private string _statusMessage = Strings.Downloads_WaitingInQueue;

    // The status line in full plus anything worth naming one per line - shown as its tooltip, since the
    // line itself is trimmed to one row. Null for no tooltip.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FailureText))]
    private string? _statusDetail;

    // OPEN-61: a failed item's status in full, selectable in place of the trimmed line.
    public string FailureText => StatusDetail ?? StatusMessage;

    // True while installing, since that stage has no byte count to report fractional progress for.
    public bool IsIndeterminateProgress => Status == DownloadQueueItemStatus.Installing;

    // Short badge text for Status.
    public string StatusLabel => Status switch
    {
        DownloadQueueItemStatus.Pending => Strings.Downloads_StatusPending,
        DownloadQueueItemStatus.Downloading => Strings.Downloads_StatusDownloading,
        DownloadQueueItemStatus.Installing => Strings.Downloads_StatusInstalling,
        DownloadQueueItemStatus.Completed => Strings.Downloads_StatusCompleted,
        DownloadQueueItemStatus.Failed => Strings.Downloads_StatusFailed,
        DownloadQueueItemStatus.Cancelled => Strings.Downloads_StatusCancelled,
        _ => Strings.Downloads_StatusUnknown,
    };

    // Whether this item is still in a stage the user can back out of.
    public bool CanCancel => Status is DownloadQueueItemStatus.Pending
        or DownloadQueueItemStatus.Downloading
        or DownloadQueueItemStatus.Installing;

    // True once this item has finished one way or another, whatever the outcome.
    public bool IsFinished => Status is DownloadQueueItemStatus.Completed
        or DownloadQueueItemStatus.Failed
        or DownloadQueueItemStatus.Cancelled;

    //
    // Replaced on retry, not reused: a CancellationTokenSource that has been cancelled stays
    // cancelled forever, so a retried item would be refused by the worker's first check before it
    // ever started. One attempt, one source.
    //
    private CancellationTokenSource _cancellation = new();

    // Cancels the download/install this item is running. The install's file-copy stage
    // runs to completion regardless, so a mod is never left half-placed.
    internal CancellationToken Token => _cancellation.Token;

    // The attempt the queue has already started preparing - a retried item can sit in the queue
    // twice, and the second entry must not start the same attempt again (OPEN-12 F7).
    internal CancellationToken? PreparedFor { get; set; }

    //
    // Puts this item back on the queue. Set by DownloadQueueViewModel.Enqueue, because the queue is
    // the only thing that owns the channel - the card just asks to go round again.
    //
    internal Action<DownloadQueueItemViewModel>? Requeue { get; set; }

    // OPEN-84 Q4: whether someone is there to ask which edition of an archive to install. Queued from
    // a click on a mod or retried by hand: yes. A list apply, Update selected or an update from the server: no.
    public bool CanAskEdition { get; set; }

    // Only what has stopped, one way or the other, and only while the queue can still take it back.
    public bool CanRetry =>
        Requeue is not null && Status is DownloadQueueItemStatus.Failed or DownloadQueueItemStatus.Cancelled;

    //
    // Runs this item again from the top.
    //
    // The same card rather than a new one: the failure is what you are looking at, and answering it
    // by appending a second card for the same mod leaves the first sitting there implying two of
    // them are outstanding. Everything the first attempt needed is still on this object - the
    // target, the install path, and the closure that resolves the version - so a retry is a reset
    // rather than a rebuild.
    //
    // A mod that failed HALF INSTALLED is not a problem here: ModInstallService removes a previous
    // version before placing files, and a retry goes through the same path, so the second attempt
    // tidies up after the first.
    //
    [RelayCommand(CanExecute = nameof(CanRetry))]
    private void Retry()
    {
        if (!CanRetry) return;

        foreach (var dependency in _dependencies)
        {
            if (dependency is { Status: DownloadQueueItemStatus.Cancelled, CanRetry: true }) dependency.Retry();
        }

        var previous = _cancellation;
        _cancellation = new CancellationTokenSource();
        previous.Dispose();

        Progress = 0;
        UnpackedBytes = null;
        ArchivePath = null;
        Asked = false;
        CanAskEdition = !DownloadOnly;
        DependenciesNotChecked = null;
        SavedPath = null;
        Failure = null;
        Status = DownloadQueueItemStatus.Pending;
        StatusMessage = Strings.Downloads_WaitingInQueue;

        Requeue!(this);
    }

    // Items queued because this one declared them as missing dependencies. Cancelling this
    // item cancels them too.
    private readonly List<DownloadQueueItemViewModel> _dependencies = [];

    // Resolves the full ModVersion (with its download Link) for this item.
    private readonly VersionLookup _resolveVersion;

    internal DownloadQueueItemViewModel(
        InstallTarget target,
        string versionLabel,
        string installPath,
        VersionLookup resolveVersion,
        bool checkDependencies,
        long? totalBytes = null,
        bool downloadOnly = false,
        string? downloadSubfolder = null)
    {
        Target = target;
        VersionLabel = versionLabel;
        InstallPath = installPath;
        _resolveVersion = resolveVersion;
        CheckDependencies = checkDependencies;
        _totalBytes = totalBytes;
        DownloadOnly = downloadOnly;
        DownloadSubfolder = downloadSubfolder;
    }

    // Opens Explorer on the saved archive with it selected - the same thing the Configs page does.
    [RelayCommand(CanExecute = nameof(HasSavedFile))]
    private void ShowInFolder()
    {
        if (SavedPath is not { } path) return;

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLog.Warn("Downloads", $"couldn't open the folder for {path}: {ex.Message}");
            StatusMessage = Strings.Common_FolderOpenFailed;
        }
    }

    [RelayCommand(CanExecute = nameof(CanReport))]
    private void Details() =>
        ReportProblemWindow.Open(ProblemFacts.Context(ProblemSource.Download, Failure, StatusMessage));

    internal Task<ModVersion?> ResolveVersionAsync(CancellationToken ct) => _resolveVersion(ShowsWaits(ct), ct);

    // Puts a wait sp-mod asked for on the card, while it is still on the attempt token belongs to.
    internal IProgress<TimeSpan> ShowsWaits(CancellationToken token) => new Progress<TimeSpan>(wait =>
    {
        if (token == Token && !IsFinished) StatusMessage = DownloadProblems.SpModWait(wait);
    });

    internal void AddDependency(DownloadQueueItemViewModel item)
    {
        _dependencies.Add(item);
        item.DependencyOf ??= this;
    }

    internal DownloadQueueItemViewModel? DependencyOf { get; private set; }

    internal IReadOnlyList<DownloadQueueItemViewModel> Dependencies => _dependencies;

    // The resolved version, once the worker has it.
    internal ModVersion? Version { get; set; }

    // Past the questions asked before downloading (not for Fika, would break, missing dependencies).
    internal bool Asked { get; set; }

    // Installs: the queue archive, ".part" beside it while incomplete. Monitor mode: the part file in the download folder.
    internal string? ArchivePath { get; set; }

    // Missing dependencies this item pulled in, which install ahead of it.
    internal List<DownloadQueueItemViewModel> InstallsFirst { get; } = [];

    // The item this one was pulled in for, while it has still to take its install turn.
    internal DownloadQueueItemViewModel? InstallsBefore { get; set; }

    // OPEN-58: the mods queued to update together with this one.
    internal IReadOnlySet<int> UpdatesWith { get; set; } = new HashSet<int>();

    // Cancels this item and every dependency queued on its behalf. A still-pending item is
    // marked Cancelled immediately; an in-flight one is signalled and settles when its worker
    // unwinds.
    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        foreach (var dependency in _dependencies)
        {
            if (dependency.CanCancel) dependency.Cancel();
        }

        if (!CanCancel) return;

        _cancellation.Cancel();

        if (Status == DownloadQueueItemStatus.Pending)
        {
            Status = DownloadQueueItemStatus.Cancelled;
            StatusMessage = Strings.Downloads_CancelledBeforeStart;
        }
        else if (!IsFinished)
        {
            // The queue settles a waiting item the moment it is cancelled (OPEN-12 F7); only one
            // still downloading or installing is left to unwind.
            StatusMessage = Strings.Downloads_Cancelling;
        }
    }

    partial void OnStatusChanged(DownloadQueueItemStatus value)
    {
        if (value == DownloadQueueItemStatus.Downloading) _downloading.Restart();
        else _downloading.Stop();

        IsTransferPaused = false;
        if (value != DownloadQueueItemStatus.Downloading) IsWaitingForSpt = false;

        // Measurements belong to one run of one stage. A retry that kept them would read its first
        // seconds against a clock that had already been restarted underneath them.
        _samples.Clear();

        OnPropertyChanged(nameof(TransferredValue));
        OnPropertyChanged(nameof(RateValue));
        OnPropertyChanged(nameof(EtaValue));
        OnPropertyChanged(nameof(HasTransferDetails));
        OnPropertyChanged(nameof(HasLiveFigures));
        OnPropertyChanged(nameof(IsIndeterminateProgress));
        OnPropertyChanged(nameof(StatusLabel));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(CanRetry));
        OnPropertyChanged(nameof(CanReport));
        OnPropertyChanged(nameof(IsFinished));
        OnPropertyChanged(nameof(IsFailed));
    }
}
