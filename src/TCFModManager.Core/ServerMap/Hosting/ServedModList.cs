using System.Text.Json;

namespace TCFModManager.Core.ServerMap.Hosting;

public sealed record ServedList
{
    public required string Path { get; init; }

    public required string Json { get; init; }

    public string? Name { get; init; }

    // Null when the file's revision isn't a whole number.
    public int? Revision { get; init; }

    public int EntryCount { get; init; }

    public string? SptVersion { get; init; }
}

// The list the players get: published.tcfmodlist, or the only .tcfmodlist in the folder. Read again whenever it changes.
public static class ServedModList
{
    public const string PreferredFileName = "published.tcfmodlist";

    public const string Extension = ".tcfmodlist";

    private static readonly object Gate = new();

    private static string? _cachedPath;
    private static long _cachedLength;
    private static DateTime _cachedWrittenUtc;
    private static ServedList? _cached;

    public static ServedList? Current(string configDirectory)
    {
        var path = Find(configDirectory);

        if (path is null)
        {
            lock (Gate) { _cached = null; _cachedPath = null; }
            return null;
        }

        FileInfo info;
        try
        {
            info = new FileInfo(path);
            if (!info.Exists) return null;
        }
        catch (IOException)
        {
            return null;
        }

        lock (Gate)
        {
            if (_cached is not null
                && _cachedPath == path
                && _cachedLength == info.Length
                && _cachedWrittenUtc == info.LastWriteTimeUtc)
            {
                return _cached;
            }
        }

        var parsed = ReadFrom(path);

        lock (Gate)
        {
            _cached = parsed;
            _cachedPath = path;
            _cachedLength = info.Length;
            _cachedWrittenUtc = info.LastWriteTimeUtc;
        }

        return parsed;
    }

    public static string? Find(string configDirectory)
    {
        try
        {
            if (!Directory.Exists(configDirectory)) return null;

            var preferred = Path.Combine(configDirectory, PreferredFileName);
            if (File.Exists(preferred)) return preferred;

            var candidates = Directory.GetFiles(configDirectory, "*" + Extension);

            return candidates.Length == 1 ? candidates[0] : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static ServedList? ReadFrom(string path)
    {
        string json;
        try
        {
            json = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object) return null;

            if (Property(root, "list") is not { ValueKind: JsonValueKind.Object } list) return null;

            var entries = Property(list, "entries");

            var name = String(list, "name");
            var revision = Property(list, "revision");

            if (name is null && Number(revision) is null) return null;

            return new ServedList
            {
                Path = path,
                Json = json,
                Name = name,
                Revision = revision is null ? 1 : Number(revision),
                EntryCount = entries is { ValueKind: JsonValueKind.Array } ? entries.Value.GetArrayLength() : 0,
                SptVersion = String(list, "sptVersion"),
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static JsonElement? Property(JsonElement element, string name)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) return property.Value;
        }

        return null;
    }

    private static string? String(JsonElement element, string name) =>
        Property(element, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static int? Number(JsonElement? element) =>
        element is { ValueKind: JsonValueKind.Number } value && value.TryGetInt32(out var number) ? number : null;
}
