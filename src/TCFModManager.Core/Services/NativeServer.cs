using System.Text;

namespace TCFModManager.Core.Services;

// SPT.Server.Linux, started on Linux itself rather than in the Wine prefix. Wine's process list
// doesn't have it, so it is read from /proc.
public static class NativeServer
{
    public const string FileName = "SPT.Server.Linux";

    // /proc/<pid>/comm holds the first 15 characters of a process's name.
    private const string Comm = "SPT.Server.Linu";

    private const string ProcRoot = @"Z:\proc";

    private static readonly TimeSpan KeepReading = TimeSpan.FromSeconds(1);
    private static readonly Lock ReadLock = new();

    private static DateTime _readAt;
    private static IReadOnlyList<string> _running = [];

    /// <summary>Whether a name from RunningBlockers is this server, which the app can't stop.</summary>
    public static bool Is(string executable) => string.Equals(executable, FileName, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether one is running from this install - or, with no install given, at all. One that can't be
    /// placed counts, as a process whose path can't be read does.
    /// </summary>
    public static bool IsRunning(string? installPath)
    {
        if (!WineHost.IsWine) return false;
        if (string.IsNullOrWhiteSpace(installPath)) return Running().Count > 0;

        if (!SptInstallationService.TryFindServerExe(installPath, out var serverExe)
            || Path.GetDirectoryName(serverExe) is not { } folder
            || !File.Exists(Path.Combine(folder, FileName)))
        {
            return false;
        }

        var running = Running();
        if (running.Count == 0) return false;

        var ours = WinePaths.ToHost(Path.Combine(folder, FileName));
        return running.Any(started => MayBe(started, ours, Resolve));
    }

    // A server's own path as it was started, against this install's.
    internal static bool MayBe(string started, string? ours, Func<string, string?> resolve)
    {
        if (ours is null || !started.StartsWith('/')) return true;

        return string.Equals(started, ours, StringComparison.Ordinal) || WinePaths.IsSame(resolve(started), ours);
    }

    private static string? Resolve(string hostPath) => WinePaths.ToHost("Z:" + hostPath.Replace('/', '\\'));

    private static IReadOnlyList<string> Running()
    {
        lock (ReadLock)
        {
            if (DateTime.UtcNow - _readAt < KeepReading) return _running;

            _running = Read(ProcRoot);
            _readAt = DateTime.UtcNow;
            return _running;
        }
    }

    /// <summary>How each running one was started: the first word of its command line.</summary>
    internal static IReadOnlyList<string> Read(string procRoot)
    {
        var found = new List<string>();

        try
        {
            foreach (var folder in Directory.EnumerateDirectories(procRoot))
            {
                if (!char.IsAsciiDigit(Path.GetFileName(folder)[0])) continue;
                if (!ReadText(Path.Combine(folder, "comm")).StartsWith(Comm, StringComparison.Ordinal)) continue;

                var started = ReadText(Path.Combine(folder, "cmdline")).Split('\0')[0];
                if (started.EndsWith(FileName, StringComparison.Ordinal)) found.Add(started);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Debug("Launch", $"couldn't read {procRoot}: {ex.Message}");
        }

        return found;
    }

    private static string ReadText(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1);
            var buffer = new byte[4096];
            var read = file.Read(buffer, 0, buffer.Length);
            return Encoding.UTF8.GetString(buffer, 0, read);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }
}
