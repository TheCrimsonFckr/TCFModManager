using System.Collections.Concurrent;

namespace TCFModManager.Core.Services;

//
// What was read out of a DLL, kept for as long as the file keeps the same size and last write time.
//
internal static class DllReadCache
{
    private const int MaxEntries = 20_000;

    private static readonly ConcurrentDictionary<(string Kind, string Path), Entry> Entries = new();

    private static int _hits;
    private static int _misses;

    private sealed record Entry(long Size, DateTime Written, object? Value);

    public static T Get<T>(string kind, string path, Func<string, T> read)
    {
        long size;
        DateTime written;
        string full;

        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return read(path);

            size = info.Length;
            written = info.LastWriteTimeUtc;
            full = info.FullName.ToUpperInvariant();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return read(path);
        }

        var key = (kind, full);
        if (Entries.TryGetValue(key, out var hit) && hit.Size == size && hit.Written == written)
        {
            Interlocked.Increment(ref _hits);
            return (T)hit.Value!;
        }

        Interlocked.Increment(ref _misses);
        var value = read(path);

        if (Entries.Count >= MaxEntries) Entries.Clear();
        Entries[key] = new Entry(size, written, value);

        return value;
    }

    public static (int Hits, int Misses) TakeCounts() =>
        (Interlocked.Exchange(ref _hits, 0), Interlocked.Exchange(ref _misses, 0));
}
