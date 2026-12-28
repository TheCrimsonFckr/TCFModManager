using System.Text.Json.Serialization;

namespace TCFModManager.Core.Models;

public enum ListConfigTake
{
    Merge,
    Whole,
}

public sealed class ListConfigFileState
{
    public required ListConfigRoot Root { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Folder { get; init; }

    public required string Path { get; init; }

    public required string ModKey { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Target { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Original { get; set; }

    public bool HadNoOriginal { get; set; }

    public Dictionary<string, string> LastApplied { get; init; } = new(StringComparer.Ordinal);

    public bool Matches(ListConfigFile file) =>
        Root == file.Root
        && string.Equals(Folder, file.Folder, StringComparison.OrdinalIgnoreCase)
        && string.Equals(Path, file.Path, StringComparison.OrdinalIgnoreCase);
}

public sealed class ListConfigListState
{
    public required Guid ListId { get; init; }

    public bool Taking { get; set; } = true;

    public ListConfigTake Take { get; set; } = ListConfigTake.Merge;

    public Dictionary<string, ListConfigTake> TakeForMod { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    public List<string> NotTakingForMods { get; init; } = [];

    public List<ListConfigFileState> Files { get; init; } = [];

    public ListConfigTake TakeFor(string modKey) =>
        TakeForMod.TryGetValue(modKey, out var take) ? take : Take;

    public bool IsTakingFor(string modKey) =>
        Taking && !NotTakingForMods.Contains(modKey, StringComparer.OrdinalIgnoreCase);

    public ListConfigFileState? FileFor(ListConfigFile file) => Files.FirstOrDefault(f => f.Matches(file));

    public static string ModKeyFor(ModListEntry entry) =>
        SpModListSource.RefFor(entry) ?? entry.Name.Trim().ToLowerInvariant();

    // Each mod's name by its key; for a mod on the list twice, the first entry's.
    public static Dictionary<string, string> NamesOf(IEnumerable<ModListEntry> entries) =>
        entries.DistinctBy(ModKeyFor, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(ModKeyFor, e => e.Name, StringComparer.OrdinalIgnoreCase);

    public static string ValueKey(ListConfigValue value) =>
        value.Section is null ? value.Key : $"[{value.Section}]{value.Key}";
}

public sealed class ListConfigData
{
    public List<ListConfigListState> Lists { get; init; } = [];
}
