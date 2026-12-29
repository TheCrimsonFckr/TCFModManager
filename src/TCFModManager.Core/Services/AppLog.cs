using System.Collections.Concurrent;
using System.Reflection;
using System.Text;

namespace TCFModManager.Core.Services;

public enum LogLevel
{
    Debug,
    Info,
    Warn,
    Error,
}

// 
// Timestamped file log under &lt;app folder&gt;\Data\logs, written on a background queue so logging
// never blocks the UI. One file per day, older files pruned. Debug is off unless Debug mode is on in
// Options, or a file named "verbose" exists next to the exe or in the log folder at start.
// 
public static class AppLog
{
    private const int RetentionDays = 7;

    private static readonly ConcurrentQueue<string> Queue = new();
    private static readonly Lock StartupGate = new();

    // Held while lines go from the queue to the file, so Flush and the background writer never open it together.
    private static readonly SemaphoreSlim FileGate = new(1, 1);

    private static readonly TimeSpan FlushWait = TimeSpan.FromSeconds(2);

    private static int _draining;
    private static bool _started;
    private static int _prunedOnDay;

    // Folder holding the log files. Safe to show the user or open in Explorer.
    public static string Directory { get; } = Path.Combine(AppPaths.DataDirectory, "logs");

    // The file today's entries go to.
    public static string CurrentFile => Path.Combine(Directory, $"tcfmm-{DateTime.Now:yyyyMMdd}.log");

    // Entries below this are dropped.
    public static LogLevel MinimumLevel { get; set; } = LogLevel.Info;

    // Whether the "verbose" marker file was there at start. Debug then stays on until the next start.
    public static bool DebugFromFile { get; private set; }

    internal static event Action<LogLevel, string, string>? Written;

    public static void Debug(string area, string message) => Write(LogLevel.Debug, area, message);

    public static void Info(string area, string message) => Write(LogLevel.Info, area, message);

    public static void Warn(string area, string message) => Write(LogLevel.Warn, area, message);

    public static void Error(string area, string message, Exception? exception = null) =>
        Write(LogLevel.Error, area, exception is null ? message : $"{message}{Environment.NewLine}{exception}");

    // 
    // Prepares the log folder, prunes old files and records a session header. Called once at
    // startup; later calls are ignored. debugMode is the switch in Options.
    // 
    public static void Start(string? extraContext = null, bool debugMode = false)
    {
        lock (StartupGate)
        {
            if (_started) return;
            _started = true;
        }

        DebugFromFile = File.Exists(Path.Combine(Directory, "verbose"))
            || File.Exists(Path.Combine(AppContext.BaseDirectory, "verbose"));
        SetDebug(debugMode);

        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            PruneOldFiles(Directory, DateTime.Now);
            _prunedOnDay = DayNumber(DateTime.Now);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Logging must never be the thing that breaks the app.
            return;
        }

        var version = Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? "unknown";

        var header = new StringBuilder()
            .AppendLine()
            .AppendLine("========================================================")
            .AppendLine($"TCF Mod Manager {version} started {DateTime.Now:yyyy-MM-dd HH:mm:ss}")
            .AppendLine($"OS {Environment.OSVersion} / .NET {Environment.Version} / {(Environment.Is64BitProcess ? "x64" : "x86")}")
            .AppendLine($"Data folder: {AppPaths.DataDirectory}")
            .AppendLine($"Log level: {LevelText(debugMode, DebugFromFile)}");

        if (WineHost.Description is { } wine) header.AppendLine(wine);

        if (!string.IsNullOrWhiteSpace(extraContext)) header.AppendLine(extraContext);

        header.Append("========================================================");

        Queue.Enqueue(header.ToString());
        Drain();
    }

    // The switch in Options, at once.
    public static void SetDebug(bool on) => MinimumLevel = LevelFor(on, DebugFromFile);

    internal static LogLevel LevelFor(bool debugMode, bool fromFile) =>
        debugMode || fromFile ? LogLevel.Debug : LogLevel.Info;

    internal static string LevelText(bool debugMode, bool fromFile) =>
        fromFile ? "Debug (a file named verbose)" : debugMode ? "Debug (Debug mode in Options)" : "Info";

    // Writes anything still queued, for use on shutdown and before the log is read.
    public static void Flush()
    {
        if (!FileGate.Wait(FlushWait)) return;

        try
        {
            System.IO.Directory.CreateDirectory(Directory);

            while (NextBatch() is { } batch) File.AppendAllText(CurrentFile, batch);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Nothing useful to do while shutting down.
        }
        finally
        {
            FileGate.Release();
        }
    }

    public static void Write(LogLevel level, string area, string message)
    {
        if (level < MinimumLevel) return;

        Written?.Invoke(level, area, message);
        Queue.Enqueue(Line(DateTime.Now, level, area, message));

        Drain();
    }

    internal static string Line(DateTime at, LogLevel level, string area, string message) =>
        $"{at:yyyy-MM-dd HH:mm:ss.fff} {level.ToString().ToUpperInvariant(),-5} [{area}] {message}";

    // Up to 64 KB of queued lines, or null when there are none.
    private static string? NextBatch()
    {
        var batch = new StringBuilder();
        while (batch.Length < 64 * 1024 && Queue.TryDequeue(out var line)) batch.Append(line).Append(Environment.NewLine);
        return batch.Length > 0 ? batch.ToString() : null;
    }

    private static void Drain()
    {
        // Only one drain loop runs at a time; others just enqueue and move on.
        if (Interlocked.CompareExchange(ref _draining, 1, 0) != 0) return;

        _ = Task.Run(DrainQueueAsync);
    }

    private static async Task DrainQueueAsync()
    {
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            var file = CurrentFile;
            PruneOnNewDay(Directory, DateTime.Now, ref _prunedOnDay);

            while (!Queue.IsEmpty)
            {
                await FileGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    if (NextBatch() is { } batch) await File.AppendAllTextAsync(file, batch).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Drop this batch and carry on rather than spinning on a locked file.
                }
                finally
                {
                    FileGate.Release();
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Log folder unavailable; discard what's queued.
            while (Queue.TryDequeue(out _)) { }
        }
        finally
        {
            Interlocked.Exchange(ref _draining, 0);
        }
    }

    private static int DayNumber(DateTime time) => DateOnly.FromDateTime(time).DayNumber;

    // Not before Start has pruned once: prunedOnDay is 0 until then.
    internal static void PruneOnNewDay(string directory, DateTime now, ref int prunedOnDay)
    {
        var today = DayNumber(now);
        if (prunedOnDay == 0 || prunedOnDay == today) return;

        prunedOnDay = today;
        try
        {
            PruneOldFiles(directory, now);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Tried again the next day.
        }
    }

    internal static void PruneOldFiles(string directory, DateTime now)
    {
        var cutoff = now.AddDays(-RetentionDays);

        foreach (var file in System.IO.Directory.EnumerateFiles(directory, "tcfmm-*.log"))
        {
            try
            {
                if (File.GetLastWriteTime(file) < cutoff) File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Leave it; it'll be retried the next day or at the next launch.
            }
        }
    }
}
