using System.Collections.Concurrent;
using System.Text.Json;

namespace TCFModManager.Core.Services;

// skipUnknown leaves out a value this version can't read instead of counting the whole file as damaged.
public sealed class JsonFile<T>(
    string path, JsonSerializerOptions? options = null, bool keepBackups = false, bool preserveDamaged = true, bool skipUnknown = false)
    where T : class
{
    public string FilePath => path;

    public T? Read()
    {
        if (!File.Exists(path)) return null;
        if (TryRead(path, out var value)) return value;

        if (keepBackups) return DamagedFiles.Recover<T>(path, TryRead);

        if (preserveDamaged) SafeFile.PreserveDamaged(path);
        return null;
    }

    private bool TryRead(string file, out T? value)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            value = JsonSerializer.Deserialize<T>(stream, options);
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException or System.Text.DecoderFallbackException)
        {
            AppLog.Debug("Json", $"{Path.GetFileName(file)}: reading it as text instead ({ex.Message})");
        }

        var json = File.ReadAllText(file);

        try
        {
            value = JsonSerializer.Deserialize<T>(json, options);
            return true;
        }
        catch (JsonException)
        {
            value = null;
            return skipUnknown && JsonSalvage.TryRead(json, options, Path.GetFileName(path), out value);
        }
    }

    public void Write(T value)
    {
        SafeFile.Write(path, stream => JsonSerializer.Serialize(stream, value, options), keepBackups);
        JsonFileCache.Forget(path);
    }
}

//
// OPEN-88 O9: what a store last loaded from its file, handed out again while the file's size and
// last-write time are unchanged. Only for callers that read and never change what they are given;
// load-change-save keeps using the store's own Load.
//
public static class JsonFileCache
{
    private static readonly ConcurrentDictionary<string, (long Length, DateTime Written, object Value)> Loaded =
        new(StringComparer.OrdinalIgnoreCase);

    public static T Shared<T>(string path, Func<T> load) where T : class
    {
        var full = Path.GetFullPath(path);
        var info = new FileInfo(full);
        if (!info.Exists) return load();

        if (Loaded.TryGetValue(full, out var hit) && hit.Length == info.Length && hit.Written == info.LastWriteTimeUtc && hit.Value is T value)
            return value;

        var loaded = load();
        Loaded[full] = (info.Length, info.LastWriteTimeUtc, loaded);
        return loaded;
    }

    public static void Forget(string path) => Loaded.TryRemove(Path.GetFullPath(path), out _);
}

public static class JsonFileOptions
{
    public static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
}
