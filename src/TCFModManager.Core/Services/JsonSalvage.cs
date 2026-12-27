using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TCFModManager.Core.Services;

//
// OPEN-103 S7: reads JSON that is well formed but holds values the type can't take, leaving out only
// those values, so each keeps its default.
//
public static class JsonSalvage
{
    private static readonly ConcurrentDictionary<string, byte> Logged = new(StringComparer.Ordinal);

    // False when the text isn't JSON, or nothing of it fits the type.
    public static bool TryRead<T>(string json, JsonSerializerOptions? options, string fileName, out T? value) where T : class
    {
        value = null;

        try
        {
            if (JsonNode.Parse(json) is not JsonObject root) return false;

            while (true)
            {
                try
                {
                    value = root.Deserialize<T>(options);
                    return true;
                }
                catch (JsonException ex)
                {
                    if (!RemoveAt(root, ex.Path)) return false;

                    if (Logged.TryAdd($"{fileName}|{ex.Path}", 0))
                        AppLog.Warn("Json", $"{fileName}: left out {ex.Path}, which this version can't read");
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            return false;
        }
    }

    // Takes out the value the path names, or the nearest one above it that is there. Never the root.
    private static bool RemoveAt(JsonObject root, string? path)
    {
        JsonNode at = root;
        Action? remove = null;

        foreach (var step in Steps(path))
        {
            JsonNode? next;

            if (at is JsonObject o && o.TryGetPropertyValue(step, out next))
            {
                remove = () => o.Remove(step);
            }
            else if (at is JsonArray a && int.TryParse(step, out var index) && index >= 0 && index < a.Count)
            {
                next = a[index];
                remove = () => a.RemoveAt(index);
            }
            else break;

            if (next is null) break;
            at = next;
        }

        remove?.Invoke();
        return remove is not null;
    }

    // JsonException.Path: $.Name, [0], and ['name'] for a name holding anything but letters and digits.
    private static IEnumerable<string> Steps(string? path)
    {
        if (path is null) yield break;

        var i = 1;
        while (i < path.Length)
        {
            if (path[i] == '.')
            {
                var end = path.IndexOfAny(['.', '['], i + 1);
                if (end < 0) end = path.Length;
                yield return path[(i + 1)..end];
                i = end;
            }
            else if (path.AsSpan(i).StartsWith("['", StringComparison.Ordinal))
            {
                var end = path.IndexOf("']", i + 2, StringComparison.Ordinal);
                if (end < 0) yield break;
                yield return path[(i + 2)..end].Replace("\\'", "'");
                i = end + 2;
            }
            else if (path[i] == '[')
            {
                var end = path.IndexOf(']', i);
                if (end < 0) yield break;
                yield return path[(i + 1)..end];
                i = end + 1;
            }
            else yield break;
        }
    }
}
