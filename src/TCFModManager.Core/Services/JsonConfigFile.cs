using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TCFModManager.Core.Services;

public enum JsonConfigUnreadable
{
    NotPlainJson,
    TooLarge,
}

public sealed record JsonConfigContext
{
    public byte[]? Shipped { get; init; }

    public JsonConfigSchema? Schema { get; init; }

    public IReadOnlyDictionary<string, string>? KeyLabels { get; init; }
}

public sealed partial class JsonConfigFile : IConfigSettingsFile
{
    private const string SectionArrow = " › ";

    private const string SchemaKey = "$schema";

    private const char PathSeparator = '\u001F';

    private const char ByteOrderMark = '﻿';

    private static readonly UTF8Encoding Utf8 = new(false);

    private static readonly JsonReaderOptions ReaderOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        MaxDepth = 64,
    };

    private static readonly JsonSerializerOptions StringWriter = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly byte[] _original;

    private readonly bool _leadingMark;

    private readonly List<Entry> _entries;

    private readonly List<BepInExConfigSetting> _settings;

    private readonly int _valueCount;

    private JsonConfigFile(byte[] original, bool leadingMark, List<Entry> entries, List<BepInExConfigSection> sections, int valueCount)
    {
        _original = original;
        _valueCount = valueCount;
        _leadingMark = leadingMark;
        _entries = entries;
        _settings = entries.Select(e => e.Setting).ToList();
        Sections = sections;
    }

    public IReadOnlyList<BepInExConfigSection> Sections { get; }

    public IReadOnlyList<BepInExConfigSetting> Settings => _settings;

    public int ChangedFromDefaultCount => _settings.Count(s => s.DiffersFromDefault);

    public bool IsModified => _settings.Any(s => s.IsModified);

    public bool WriteRefused { get; private set; }

    public IReadOnlyList<string> PathOf(BepInExConfigSetting setting) =>
        _entries.FirstOrDefault(e => ReferenceEquals(e.Setting, setting))?.Path ?? [];

    public static JsonConfigFile? Read(string text, JsonConfigContext? context, out JsonConfigUnreadable? reason)
    {
        reason = null;

        var leadingMark = text.Length > 0 && text[0] == ByteOrderMark;
        var bytes = Utf8.GetBytes(leadingMark ? text[1..] : text);

        if (bytes.Length > JsonConfigMerge.MaxBytes)
        {
            reason = JsonConfigUnreadable.TooLarge;
            return null;
        }

        if (ReadValues(bytes) is not { } values)
        {
            reason = JsonConfigUnreadable.NotPlainJson;
            return null;
        }

        if (values.Count > JsonConfigMerge.MaxValues)
        {
            reason = JsonConfigUnreadable.TooLarge;
            return null;
        }

        var shipped = ShippedValues(context?.Shipped);
        var labels = context?.KeyLabels;
        var source = new SourceText(bytes);
        var entries = new List<Entry>();
        var sectionOrder = new List<string>();
        var sectionNames = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var value in values)
        {
            var sectionPath = value.Path[..^1];
            var sectionKey = SectionKeyOf(value.Path);

            if (!sectionNames.ContainsKey(sectionKey))
            {
                sectionNames[sectionKey] = string.Join(SectionArrow, sectionPath.Select(s => Label(s, labels)));
                sectionOrder.Add(sectionKey);
            }

            var hint = context?.Schema?.For(value.Path);
            var display = Display(bytes, value);
            shipped.TryGetValue(value.Joined, out var shippedValue);

            entries.Add(new Entry(
                Setting(value, display, sectionNames[sectionKey], hint, shippedValue, Describe(source, value, hint)),
                value.Path,
                sectionKey,
                value.Start,
                value.Length,
                value.Kind,
                display));
        }

        var sections = sectionOrder
            .Select(key => new BepInExConfigSection
            {
                Name = sectionNames[key],
                Settings = entries
                    .Where(e => e.SectionKey == key)
                    .Select(e => e.Setting)
                    .ToList(),
            })
            .ToList();

        return new JsonConfigFile(bytes, leadingMark, entries, sections, values.Count);
    }

    private static string SectionKeyOf(string[] path) => string.Join(PathSeparator, path[..^1]);

    public string ToText()
    {
        WriteRefused = false;

        var edits = new List<(int Start, int Length, byte[] Text)>();
        var expected = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var entry in _entries)
        {
            var setting = entry.Setting;
            if (setting.IsReadOnly || string.Equals(setting.Value, entry.Parsed, StringComparison.Ordinal)) continue;

            if (JsonText(entry) is not { } json)
            {
                WriteRefused = true;
                continue;
            }

            edits.Add((entry.Start, entry.Length, Utf8.GetBytes(json)));
            expected[string.Join(PathSeparator, entry.Path)] = json;
        }

        var bytes = Splice(_original, edits);

        if (edits.Count > 0 && !Verify(bytes, expected, _valueCount))
        {
            WriteRefused = true;
            bytes = _original;
        }

        var text = Utf8.GetString(bytes);
        return _leadingMark ? ByteOrderMark + text : text;
    }

    public void ResetAllToDefault()
    {
        foreach (var setting in _settings) setting.ResetToDefault();
    }

    private static BepInExConfigSetting Setting(
        RawValue value,
        string display,
        string section,
        JsonSchemaHint? hint,
        RawValue? shipped,
        string description)
    {
        var readOnly = value.Kind is JsonValueKind.Null or JsonValueKind.Array or JsonValueKind.Object || hint?.IsConst == true;
        var choices = readOnly ? [] : Choices(value.Kind, hint);
        var ranged = !readOnly && value.Kind == JsonValueKind.Number && hint?.Minimum is not null && hint.Maximum is not null;

        return new BepInExConfigSetting
        {
            Section = section,
            Key = value.Path[^1],
            Description = description,
            SettingType = readOnly ? null : TypeOf(value.Kind, hint),
            DefaultValue = readOnly ? null : DefaultOf(value.Kind, shipped, hint),
            AcceptableValues = choices,
            RangeMinimum = ranged ? hint!.Minimum!.Value.ToString(CultureInfo.InvariantCulture) : null,
            RangeMaximum = ranged ? hint!.Maximum!.Value.ToString(CultureInfo.InvariantCulture) : null,
            IsReadOnly = readOnly,
            OriginalValue = display,
            Value = display,
            LineIndex = -1,
        };
    }

    private static string? TypeOf(JsonValueKind kind, JsonSchemaHint? hint) => kind switch
    {
        JsonValueKind.True => "Boolean",
        JsonValueKind.Number => string.Equals(hint?.Type, "integer", StringComparison.Ordinal) ? "Int64" : "Double",
        JsonValueKind.String => "String",
        _ => null,
    };

    private static IReadOnlyList<string> Choices(JsonValueKind kind, JsonSchemaHint? hint)
    {
        if (hint is null || hint.Enum.Count == 0) return [];

        var wanted = kind == JsonValueKind.True ? JsonValueKind.True : kind;
        var choices = new List<string>();

        foreach (var option in hint.Enum)
        {
            var optionKind = option.ValueKind == JsonValueKind.False ? JsonValueKind.True : option.ValueKind;
            if (optionKind != wanted) return [];

            choices.Add(option.ValueKind == JsonValueKind.String ? option.GetString() ?? string.Empty : option.GetRawText());
        }

        return kind == JsonValueKind.True ? [] : choices;
    }

    private static string? DefaultOf(JsonValueKind kind, RawValue? shipped, JsonSchemaHint? hint)
    {
        if (shipped is { } fromFile && fromFile.Kind == kind && fromFile.Display is { } display) return display;

        if (hint?.Default is not { } fromSchema) return null;

        var schemaKind = fromSchema.ValueKind == JsonValueKind.False ? JsonValueKind.True : fromSchema.ValueKind;
        if (schemaKind != kind) return null;

        return fromSchema.ValueKind switch
        {
            JsonValueKind.String => fromSchema.GetString(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => fromSchema.GetRawText(),
        };
    }

    private static string? JsonText(Entry entry)
    {
        var value = entry.Setting.Value.Trim();

        switch (entry.Kind)
        {
            case JsonValueKind.String:
                return JsonSerializer.Serialize(entry.Setting.Value, StringWriter);

            case JsonValueKind.True:
                return bool.TryParse(value, out var on) ? (on ? "true" : "false") : null;

            case JsonValueKind.Number:
                if (JsonNumber().IsMatch(value)) return value;
                return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)
                    ? number.ToString("R", CultureInfo.InvariantCulture)
                    : null;

            default:
                return null;
        }
    }

    private static bool Verify(byte[] bytes, Dictionary<string, string> expected, int valueCount)
    {
        if (ReadValues(bytes) is not { } values || values.Count != valueCount) return false;

        var found = values.ToDictionary(v => v.Joined, v => Utf8.GetString(bytes, v.Start, v.Length), StringComparer.Ordinal);
        return expected.All(e => found.TryGetValue(e.Key, out var text) && string.Equals(text, e.Value, StringComparison.Ordinal));
    }

    private static byte[] Splice(byte[] original, List<(int Start, int Length, byte[] Text)> edits)
    {
        if (edits.Count == 0) return original;

        var result = new List<byte>(original.Length + 64);
        result.AddRange(original);

        foreach (var edit in edits.OrderByDescending(e => e.Start))
        {
            result.RemoveRange(edit.Start, edit.Length);
            result.InsertRange(edit.Start, edit.Text);
        }

        return [.. result];
    }

    private static Dictionary<string, RawValue> ShippedValues(byte[]? shipped)
    {
        if (shipped is null || shipped.Length > JsonConfigMerge.MaxBytes) return [];

        var bytes = shipped.Length >= 3 && shipped[0] == 0xEF && shipped[1] == 0xBB && shipped[2] == 0xBF
            ? shipped[3..]
            : shipped;

        if (ReadValues(bytes) is not { } values) return [];

        return values
            .GroupBy(v => v.Joined, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Last() with { Display = Display(bytes, g.Last()) }, StringComparer.Ordinal);
    }

    private static List<RawValue>? ReadValues(byte[] utf8)
    {
        var values = new List<RawValue>();
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var segments = new List<string>();
        var keyStart = -1;

        try
        {
            var reader = new Utf8JsonReader(utf8, ReaderOptions);

            while (reader.Read())
            {
                switch (reader.TokenType)
                {
                    case JsonTokenType.StartObject:
                        segments.Add(string.Empty);
                        break;

                    case JsonTokenType.EndObject:
                        if (segments.Count > 0) segments.RemoveAt(segments.Count - 1);
                        break;

                    case JsonTokenType.PropertyName:
                        if (segments.Count > 0) segments[^1] = reader.GetString() ?? string.Empty;
                        keyStart = (int)reader.TokenStartIndex;
                        break;

                    case JsonTokenType.StartArray:
                    {
                        var start = (int)reader.TokenStartIndex;
                        reader.Skip();
                        Add(JsonValueKind.Array, start, (int)reader.BytesConsumed);
                        break;
                    }

                    case JsonTokenType.String:
                        Add(JsonValueKind.String, (int)reader.TokenStartIndex, (int)reader.BytesConsumed);
                        break;

                    case JsonTokenType.Number:
                        Add(JsonValueKind.Number, (int)reader.TokenStartIndex, (int)reader.BytesConsumed);
                        break;

                    case JsonTokenType.True:
                    case JsonTokenType.False:
                        Add(JsonValueKind.True, (int)reader.TokenStartIndex, (int)reader.BytesConsumed);
                        break;

                    case JsonTokenType.Null:
                        Add(JsonValueKind.Null, (int)reader.TokenStartIndex, (int)reader.BytesConsumed);
                        break;
                }
            }
        }
        catch (JsonException)
        {
            return null;
        }

        return values;

        void Add(JsonValueKind kind, int start, int end)
        {
            if (segments.Count == 0) return;
            if (segments.Count == 1 && segments[0] == SchemaKey) return;

            var path = segments.ToArray();
            var joined = string.Join(PathSeparator, path);
            var value = new RawValue(path, joined, start, end - start, kind, keyStart);

            if (seen.TryGetValue(joined, out var earlier))
            {
                values[earlier] = value;
                return;
            }

            seen[joined] = values.Count;
            values.Add(value);
        }
    }

    private static string Display(byte[] utf8, RawValue value)
    {
        var slice = new ReadOnlySpan<byte>(utf8, value.Start, value.Length);

        switch (value.Kind)
        {
            case JsonValueKind.String:
            {
                var reader = new Utf8JsonReader(slice);
                reader.Read();
                return reader.GetString() ?? string.Empty;
            }

            case JsonValueKind.Array:
                try
                {
                    using var document = JsonDocument.Parse(slice.ToArray(), new JsonDocumentOptions
                    {
                        CommentHandling = JsonCommentHandling.Skip,
                        AllowTrailingCommas = true,
                    });
                    return JsonSerializer.Serialize(document.RootElement, StringWriter);
                }
                catch (JsonException)
                {
                    return Utf8.GetString(slice);
                }

            case JsonValueKind.True:
                return Utf8.GetString(slice).Trim();

            default:
                return Utf8.GetString(slice).Trim();
        }
    }

    private static string Label(string segment, IReadOnlyDictionary<string, string>? labels) =>
        labels is not null && labels.TryGetValue(segment, out var label) && label.Length > 0 ? label : segment;

    private static string Describe(SourceText source, RawValue value, JsonSchemaHint? hint)
    {
        var fromSchema = new[] { hint?.Title, hint?.Description }
            .Where(t => t is not null && !string.Equals(t, value.Path[^1], StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (fromSchema.Count > 0) return string.Join("\n", fromSchema);

        return string.Join("\n", CommentLines(source, value).Select(Clean).Where(Keep));
    }

    private static List<string> CommentLines(SourceText source, RawValue value)
    {
        var lines = new List<string>();
        var text = source.Text;
        var keyChar = source.CharAt(Math.Max(0, value.KeyStart));
        var valueEnd = source.CharAt(value.Start + value.Length);

        var lineStart = text.LastIndexOf('\n', Math.Max(0, keyChar - 1)) + 1;
        if (value.KeyStart >= 0 && string.IsNullOrWhiteSpace(text[lineStart..keyChar]))
        {
            var above = new List<string>();
            var cursor = lineStart - 1;

            while (cursor > 0)
            {
                var previousStart = text.LastIndexOf('\n', cursor - 1) + 1;
                var line = text[previousStart..cursor].TrimEnd('\r').Trim();

                if (line.StartsWith("//", StringComparison.Ordinal))
                {
                    above.Insert(0, line);
                    cursor = previousStart - 1;
                    continue;
                }

                if (line.EndsWith("*/", StringComparison.Ordinal))
                {
                    var block = new List<string> { line };
                    var blockCursor = previousStart - 1;

                    while (!block[0].Contains("/*", StringComparison.Ordinal) && blockCursor > 0)
                    {
                        var start = text.LastIndexOf('\n', blockCursor - 1) + 1;
                        block.Insert(0, text[start..blockCursor].TrimEnd('\r').Trim());
                        blockCursor = start - 1;
                    }

                    if (!block[0].TrimStart().StartsWith("/*", StringComparison.Ordinal)) break;

                    above.InsertRange(0, block);
                    cursor = blockCursor;
                    continue;
                }

                break;
            }

            lines.AddRange(above);
        }

        var lineEnd = text.IndexOf('\n', Math.Min(valueEnd, text.Length));
        var rest = text[Math.Min(valueEnd, text.Length)..(lineEnd < 0 ? text.Length : lineEnd)].TrimEnd('\r').TrimStart();
        if (rest.StartsWith(',')) rest = rest[1..].TrimStart();
        if (rest.StartsWith("//", StringComparison.Ordinal) || rest.StartsWith("/*", StringComparison.Ordinal)) lines.Add(rest);

        return lines;
    }

    private static string Clean(string line)
    {
        var cleaned = line.Trim();
        if (cleaned.StartsWith("//", StringComparison.Ordinal)) cleaned = cleaned[2..];
        if (cleaned.StartsWith("/*", StringComparison.Ordinal)) cleaned = cleaned[2..];
        if (cleaned.EndsWith("*/", StringComparison.Ordinal)) cleaned = cleaned[..^2];

        cleaned = cleaned.Trim();
        if (cleaned.StartsWith('*')) cleaned = cleaned[1..].Trim();

        return cleaned;
    }

    private static bool Keep(string line) =>
        line.Length > 0 && !line.StartsWith('#') && LetterOrDigit().IsMatch(line);

    [GeneratedRegex(@"[\p{L}\p{N}]")]
    private static partial Regex LetterOrDigit();

    [GeneratedRegex(@"^-?(0|[1-9][0-9]*)(\.[0-9]+)?([eE][+-]?[0-9]+)?$")]
    private static partial Regex JsonNumber();

    private sealed record RawValue(string[] Path, string Joined, int Start, int Length, JsonValueKind Kind, int KeyStart)
    {
        public string? Display { get; init; }
    }

    private sealed class SourceText
    {
        private readonly int[] _charAt;

        public SourceText(byte[] utf8)
        {
            Text = Utf8.GetString(utf8);
            _charAt = new int[utf8.Length + 1];

            var chars = 0;
            var i = 0;
            while (i < utf8.Length)
            {
                var lead = utf8[i];
                var length = lead < 0x80 ? 1 : lead >= 0xF0 ? 4 : lead >= 0xE0 ? 3 : lead >= 0xC0 ? 2 : 1;
                var width = length == 4 ? 2 : 1;

                for (var j = 0; j < length && i + j < utf8.Length; j++) _charAt[i + j] = chars;

                chars += width;
                i += length;
            }

            _charAt[utf8.Length] = Math.Min(chars, Text.Length);
        }

        public string Text { get; }

        public int CharAt(int byteOffset) => _charAt[Math.Clamp(byteOffset, 0, _charAt.Length - 1)];
    }

    private sealed record Entry(
        BepInExConfigSetting Setting,
        string[] Path,
        string SectionKey,
        int Start,
        int Length,
        JsonValueKind Kind,
        string Parsed);
}
