using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using TCFModManager.Core.Services;

namespace TCFModManager.App.Services;

public enum StartupPoint
{
    OnStartup,
    WaitedForPreviousCopy,
    SingleInstanceClaimed,
    DataFolderMigration,
    LogStarted,
    Language,
    ThemeAndBehaviours,
    OlderFolderMigrations,
    PageGates,
    AppUpdateSweep,
    InstallRecovery,
    UpdateToasts,
    WindowBuilt,
    WindowShown,
    OnStartupDone,
    WindowInitialized,
    WindowLoaded,
    NavigationAttached,
    PollingAndDownloadsRestored,
    StartPageNavigated,
    WindowLoadedDone,
    AppUpdateCheck,
    ServerMapConnect,
    BrokenModRecovery,
    SpModSignInCheck,
    BrowseStarted,
    BrowseSptVersions,
    BrowseCatalog,
    BrowseAddons,
    BrowseInstalledIndex,
    BrowseFirstPage,
    InstalledCatalog,
    InstalledScanned,
    InstalledView,
}

//
// OPEN-87 S2: where the time goes between the process starting and the start page being usable.
// Debug lines under [Startup], timed from the process start; one Info line when the start page is
// ready. Points taken before the log is started are held until it is.
//
public static class StartupTimeline
{
    private readonly record struct Entry(string Step, double At, double? Since, double? From, bool AfterReady);

    private static readonly double WindowMs = TimeSpan.FromMinutes(2).TotalMilliseconds;
    private static readonly Lock Gate = new();
    private static readonly List<Entry> Held = [];
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static readonly double Offset = OffsetFromProcessStart();

    private static double _lastMark;
    private static bool _logStarted;
    private static double? _readyAt;

    public static double NowMs => Offset + Clock.Elapsed.TotalMilliseconds;

    public static bool IsStartPageReady
    {
        get
        {
            lock (Gate) return _readyAt is not null;
        }
    }

    public static void Mark(StartupPoint point)
    {
        var at = NowMs;
        if (at > WindowMs) return;

        Entry entry;
        lock (Gate)
        {
            entry = new Entry(point.ToString(), at, at - _lastMark, null, IsAfterReady(at));
            _lastMark = at;
        }

        Write(entry);
    }

    public static async Task Track(StartupPoint point, Task work)
    {
        var from = NowMs;
        try
        {
            await work;
        }
        finally
        {
            var to = NowMs;
            if (to <= WindowMs)
            {
                Entry entry;
                lock (Gate) entry = new Entry(point.ToString(), to, null, from, IsAfterReady(to));
                Write(entry);
            }
        }
    }

    public static void LogStarted()
    {
        Entry[] held;
        lock (Gate)
        {
            _logStarted = true;
            held = [.. Held];
            Held.Clear();
        }

        foreach (var entry in held) Log(entry);
    }

    public static void Ready(string page)
    {
        var at = NowMs;
        lock (Gate)
        {
            if (_readyAt is not null) return;
            _readyAt = at;
        }

        AppLog.Info("Startup", $"{page} ready {at:0} ms after the app started");
    }

    public static void ReadyWhenDrawn(string page)
    {
        if (IsStartPageReady || Application.Current?.Dispatcher is not { } dispatcher) return;

        _ = dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => Ready(page));
    }

    private static bool IsAfterReady(double at) => _readyAt is { } ready && at > ready;

    private static void Write(Entry entry)
    {
        lock (Gate)
        {
            if (!_logStarted)
            {
                Held.Add(entry);
                return;
            }
        }

        Log(entry);
    }

    private static void Log(Entry e) =>
        AppLog.Debug("Startup", e.From is { } from
            ? $"+{e.At:0} ms {e.Step}: {e.At - from:0} ms, from +{from:0}{(e.AfterReady ? " (after the start page)" : "")}"
            : $"+{e.At:0} ms (+{e.Since:0}) {e.Step}{(e.AfterReady ? " (after the start page)" : "")}");

    private static double OffsetFromProcessStart()
    {
        try
        {
            using var process = Process.GetCurrentProcess();
            var since = (DateTime.Now - process.StartTime).TotalMilliseconds;
            return since > 0 ? since : 0;
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            return 0;
        }
    }
}
