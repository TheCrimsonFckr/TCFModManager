using System.Collections.Concurrent;
using System.Text.Json;

namespace TCFModManager.Core.Services;

//
// What was read out of a DLL, kept for as long as the file keeps the same size and last write time.
//
// OPEN-88 O13: kept on disk too (data\dllReads.json), so a launch opens only the DLLs that changed
// instead of every DLL in the install. O14: two scans asking for the same DLL at once share one read.
//
internal static class DllReadCache
{
    private const int MaxEntries = 20_000;

    private const int FileVersion = 1;

    private static readonly JsonSerializerOptions Options = new() { IncludeFields = true };

    private static readonly ConcurrentDictionary<(string Kind, string Path), Entry> Entries = new();

    private static readonly ConcurrentDictionary<(string Kind, string Path, long Size, DateTime Written), Lazy<object?>> Reading = new();

    private static readonly Lazy<bool> Loaded = new(Load);

    private static readonly object SaveGate = new();

    private static int _hits;
    private static int _misses;
    private static int _changed;

    private sealed class Entry(long size, DateTime written)
    {
        public long Size { get; } = size;

        public DateTime Written { get; } = written;

        public bool HasValue { get; set; }

        public object? Value { get; set; }

        public JsonElement? Stored { get; set; }
    }

    private sealed record StoredEntry(string K, string P, long S, long W, JsonElement J);

    private sealed record StoredFile(int V, List<StoredEntry> E);

    private static string FilePath => Path.Combine(AppPaths.DataDirectory, "dllReads.json");

    public static T Get<T>(string kind, string path, Func<string, T> read)
    {
        _ = Loaded.Value;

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
        if (Entries.TryGetValue(key, out var hit) && hit.Size == size && hit.Written == written && TryValue<T>(hit, out var known))
        {
            Interlocked.Increment(ref _hits);
            return known;
        }

        Interlocked.Increment(ref _misses);

        var reading = (kind, full, size, written);
        var once = Reading.GetOrAdd(reading, _ => new Lazy<object?>(() => read(path), LazyThreadSafetyMode.ExecutionAndPublication));
        T value;
        try
        {
            value = (T)once.Value!;
        }
        finally
        {
            Reading.TryRemove(new KeyValuePair<(string, string, long, DateTime), Lazy<object?>>(reading, once));
        }

        if (Entries.Count >= MaxEntries) Entries.Clear();
        Entries[key] = new Entry(size, written) { HasValue = true, Value = value };
        Interlocked.Exchange(ref _changed, 1);

        return value;
    }

    private static bool TryValue<T>(Entry entry, out T value)
    {
        if (entry.HasValue)
        {
            value = (T)entry.Value!;
            return true;
        }

        if (entry.Stored is not { } stored)
        {
            value = default!;
            return false;
        }

        try
        {
            object? read = typeof(T) == typeof(IReadOnlySet<string>)
                ? stored.Deserialize<HashSet<string>>(Options)
                : stored.Deserialize<T>(Options);

            entry.Value = read;
            entry.Stored = null;
            entry.HasValue = true;
            value = (T)read!;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException or InvalidCastException)
        {
            AppLog.Debug("Scan", $"stored DLL read not usable, reading again: {ex.Message}");
            value = default!;
            return false;
        }
    }

    public static (int Hits, int Misses) TakeCounts() =>
        (Interlocked.Exchange(ref _hits, 0), Interlocked.Exchange(ref _misses, 0));

    private static bool Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return true;

            using var stream = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (JsonSerializer.Deserialize<StoredFile>(stream, Options) is not { V: FileVersion } file) return true;

            foreach (var stored in file.E)
                Entries[(stored.K, stored.P)] = new Entry(stored.S, new DateTime(stored.W, DateTimeKind.Utc)) { Stored = stored.J };

            AppLog.Debug("Scan", $"DLL read cache: {file.E.Count} entries from disk");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            AppLog.Debug("Scan", $"DLL read cache not loaded: {ex.Message}");
        }

        return true;
    }

    // Writes the cache when anything was read from a DLL since the last write.
    public static void Save()
    {
        if (Interlocked.Exchange(ref _changed, 0) == 0) return;

        lock (SaveGate)
        {
            try
            {
                var entries = new List<StoredEntry>(Entries.Count);
                var gone = 0;
                foreach (var ((kind, path), entry) in Entries)
                {
                    if (!File.Exists(path))
                    {
                        Entries.TryRemove((kind, path), out _);
                        gone++;
                        continue;
                    }

                    var json = entry.HasValue
                        ? JsonSerializer.SerializeToElement(entry.Value, entry.Value?.GetType() ?? typeof(object), Options)
                        : entry.Stored;

                    if (json is { } element) entries.Add(new StoredEntry(kind, path, entry.Size, entry.Written.Ticks, element));
                }

                SafeFile.Write(FilePath, stream => JsonSerializer.Serialize(stream, new StoredFile(FileVersion, entries), Options));
                if (gone > 0) AppLog.Debug("Scan", $"DLL read cache: {entries.Count} kept, {gone} for files no longer there dropped");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                AppLog.Debug("Scan", $"DLL read cache not saved: {ex.Message}");
                Interlocked.Exchange(ref _changed, 1);
            }
        }
    }
}
