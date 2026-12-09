using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TCFModManager.Core.Services;

public sealed record JsonSchemaHint
{
    public string? Type { get; init; }

    public IReadOnlyList<JsonElement> Enum { get; init; } = [];

    public decimal? Minimum { get; init; }

    public decimal? Maximum { get; init; }

    public JsonElement? Default { get; init; }

    public string? Title { get; init; }

    public string? Description { get; init; }

    public bool IsConst { get; init; }
}

public sealed class JsonConfigSchema
{
    public const int MaxBytes = 1024 * 1024;

    private const int MaxRefDepth = 16;

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        MaxDepth = 128,
    };

    private readonly JsonElement _root;

    private JsonConfigSchema(JsonElement root) => _root = root;

    public static JsonConfigSchema? Parse(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text, DocumentOptions);
            return document.RootElement.ValueKind == JsonValueKind.Object
                ? new JsonConfigSchema(document.RootElement.Clone())
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static JsonConfigSchema? Load(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > MaxBytes) return null;

            return Parse(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Debug("Configs", $"couldn't read the schema {path}: {ex.Message}");
            return null;
        }
    }

    public static string? Locate(string configPath, string configText, string boundaryFolder)
    {
        var folder = Path.GetDirectoryName(configPath);
        if (folder is null) return null;

        if (DeclaredSchema(configText) is { } declared && !IsRemote(declared))
        {
            try
            {
                var candidate = Path.GetFullPath(Path.Combine(folder, declared.Replace('/', Path.DirectorySeparatorChar)));
                if (IsInside(boundaryFolder, candidate) && File.Exists(candidate)) return candidate;
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                AppLog.Debug("Configs", $"{configPath} names a schema that isn't a usable path: {declared}");
            }
        }

        var beside = Path.Combine(folder, Path.GetFileNameWithoutExtension(configPath) + ".schema.json");
        return File.Exists(beside) ? beside : null;
    }

    public JsonSchemaHint? For(IReadOnlyList<string> path)
    {
        var node = _root;

        foreach (var segment in path)
        {
            if (Child(node, segment) is not { } child) return null;
            node = child;
        }

        return HintOf(node);
    }

    private JsonElement? Child(JsonElement node, string key)
    {
        foreach (var candidate in Expand(node))
        {
            if (candidate.TryGetProperty("properties", out var properties)
                && properties.ValueKind == JsonValueKind.Object
                && properties.TryGetProperty(key, out var named))
            {
                return named;
            }
        }

        foreach (var candidate in Expand(node))
        {
            if (!candidate.TryGetProperty("patternProperties", out var patterns) || patterns.ValueKind != JsonValueKind.Object)
                continue;

            foreach (var pattern in patterns.EnumerateObject())
            {
                if (Matches(pattern.Name, key)) return pattern.Value;
            }
        }

        foreach (var candidate in Expand(node))
        {
            if (candidate.TryGetProperty("additionalProperties", out var additional) && additional.ValueKind == JsonValueKind.Object)
                return additional;
        }

        return null;
    }

    private JsonSchemaHint HintOf(JsonElement node)
    {
        var layers = Expand(node).ToList();

        JsonElement? First(string keyword)
        {
            foreach (var layer in layers)
            {
                if (layer.TryGetProperty(keyword, out var value)) return value;
            }

            return null;
        }

        var enumValues = First("enum") is { ValueKind: JsonValueKind.Array } list
            ? list.EnumerateArray().ToList()
            : [];

        return new JsonSchemaHint
        {
            Type = TypeOf(First("type")),
            Enum = enumValues,
            Minimum = NumberOf(First("minimum")),
            Maximum = NumberOf(First("maximum")),
            Default = First("default"),
            Title = StringOf(First("title")),
            Description = StringOf(First("description")),
            IsConst = First("const") is not null,
        };
    }

    private IEnumerable<JsonElement> Expand(JsonElement node)
    {
        var current = node;

        for (var depth = 0; depth <= MaxRefDepth && current.ValueKind == JsonValueKind.Object; depth++)
        {
            yield return current;

            if (current.TryGetProperty("allOf", out var allOf) && allOf.ValueKind == JsonValueKind.Array)
            {
                foreach (var part in allOf.EnumerateArray())
                {
                    if (part.ValueKind == JsonValueKind.Object) yield return Resolve(part) ?? part;
                }
            }

            if (!current.TryGetProperty("$ref", out var reference)
                || reference.ValueKind != JsonValueKind.String
                || Pointer(reference.GetString()) is not { } target)
            {
                yield break;
            }

            current = target;
        }
    }

    private JsonElement? Resolve(JsonElement node) =>
        node.TryGetProperty("$ref", out var reference) && reference.ValueKind == JsonValueKind.String
            ? Pointer(reference.GetString())
            : null;

    private JsonElement? Pointer(string? reference)
    {
        if (reference is null || !reference.StartsWith('#')) return null;

        var node = _root;
        foreach (var raw in reference[1..].Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var segment = Uri.UnescapeDataString(raw).Replace("~1", "/").Replace("~0", "~");

            if (node.ValueKind == JsonValueKind.Object && node.TryGetProperty(segment, out var next))
            {
                node = next;
                continue;
            }

            if (node.ValueKind == JsonValueKind.Array
                && int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out var index)
                && index < node.GetArrayLength())
            {
                node = node[index];
                continue;
            }

            return null;
        }

        return node;
    }

    private static string? TypeOf(JsonElement? type) => type switch
    {
        { ValueKind: JsonValueKind.String } single => single.GetString(),
        { ValueKind: JsonValueKind.Array } several => several.EnumerateArray()
            .Where(t => t.ValueKind == JsonValueKind.String)
            .Select(t => t.GetString())
            .FirstOrDefault(t => t is not "null"),
        _ => null,
    };

    private static decimal? NumberOf(JsonElement? value) =>
        value is { ValueKind: JsonValueKind.Number } number && number.TryGetDecimal(out var parsed) ? parsed : null;

    private static string? StringOf(JsonElement? value) =>
        value is { ValueKind: JsonValueKind.String } text && text.GetString() is { Length: > 0 } s ? s : null;

    private static bool Matches(string pattern, string key)
    {
        try
        {
            return Regex.IsMatch(key, pattern, RegexOptions.None, TimeSpan.FromMilliseconds(100));
        }
        catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException)
        {
            return false;
        }
    }

    private static string? DeclaredSchema(string configText)
    {
        try
        {
            using var document = JsonDocument.Parse(configText, DocumentOptions);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("$schema", out var declared)
                && declared.ValueKind == JsonValueKind.String
                    ? declared.GetString()
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool IsRemote(string reference) =>
        reference.Contains("://", StringComparison.Ordinal) || reference.StartsWith("urn:", StringComparison.OrdinalIgnoreCase);

    private static bool IsInside(string folder, string path)
    {
        var root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return path.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }
}
