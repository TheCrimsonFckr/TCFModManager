using System.Text.Json;
using TCFModManager.Core.Models;

namespace TCFModManager.Core.Services;

//
// The rules for a mod list's contents, for anything that changes one entry at a time.
//
// Capture builds a whole set in one pass and dedupes as it goes (ModListCapture.BuildEntries);
// adding a mod by hand asks the same question against a list that already exists. Both have to
// answer it the same way, or the same mod ends up on one list twice under two spellings of its
// name - which the planner would then match to the same installed mod twice.
//
public static class ModListEntries
{
    //
    // Whether two entries name the same mod.
    //
    // The id decides it when both carry one - and it is the id *and* the addon flag, never the
    // number alone: sp-mod.com numbers addons in their own sequence, so addon 116 and mod 116 are
    // two unrelated things. Falls back to the name, which is all an unresolved entry has, and is
    // also the only join between a hand-added catalog mod and a folder the scanner found.
    //
    public static bool SameMod(ModListEntry a, ModListEntry b)
    {
        if (a.ModId is { } left && b.ModId is { } right) return left == right && a.IsAddon == b.IsAddon;

        return string.Equals(a.Name.Trim(), b.Name.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public static bool Contains(IEnumerable<ModListEntry> entries, ModListEntry entry) =>
        entries.Any(e => SameMod(e, entry));

    //
    // Edits made to a list and not saved, made again on the list as it is now. `before` is what the
    // edits were made to. An entry changed in both places takes the edit; one gone from `now` stays gone.
    //
    public static List<ModListEntry> Reapply(
        IReadOnlyCollection<ModListEntry> before, IReadOnlyCollection<ModListEntry> edited, IReadOnlyCollection<ModListEntry> now)
    {
        var result = new List<ModListEntry>();

        foreach (var entry in now)
        {
            var was = before.FirstOrDefault(e => SameMod(e, entry));
            var mine = edited.FirstOrDefault(e => SameMod(e, entry));

            if (mine is null && was is not null) continue;
            result.Add(mine is null || was is null || Same(was, mine) ? entry : mine);
        }

        result.AddRange(edited.Where(e => !Contains(before, e) && !Contains(now, e)));
        return result;
    }

    // Whether two sets of entries say the same thing, in any order.
    public static bool SameContents(IReadOnlyCollection<ModListEntry> a, IReadOnlyCollection<ModListEntry> b) =>
        a.Count == b.Count && a.All(entry => b.FirstOrDefault(e => SameMod(e, entry)) is { } other && Same(entry, other));

    private static bool Same(ModListEntry a, ModListEntry b) =>
        ReferenceEquals(a, b) || JsonSerializer.Serialize(a) == JsonSerializer.Serialize(b);

    // The order a list holds its entries in - by name, the same order capture writes them.
    public static List<ModListEntry> Sorted(IEnumerable<ModListEntry> entries) =>
        [.. entries.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)];

    //
    // An entry for a mod this install doesn't have, added by hand from the cached catalog.
    //
    // Deliberately not pinned to a version. A captured pin records a build somebody here is
    // actually running; a pin invented from whatever the catalog cache last saw would name a build
    // nobody has tried, and would be wrong the moment the author publishes again. Unpinned means
    // "the newest published", which is what the planner installs and what adding it meant.
    //
    public static ModListEntry ForCatalogMod(int modId, string name, string? guid = null, bool isAddon = false) => new()
    {
        Name = name.Trim(),
        ModId = modId,
        IsAddon = isAddon,
        Guid = string.IsNullOrWhiteSpace(guid) ? null : guid.Trim(),
    };

    //
    // The same entry with another scope. ModListEntry is a class with init-only properties, so this
    // is a rebuild; every field is carried across, because a missed one would silently drop a pin.
    //
    public static ModListEntry WithScope(ModListEntry source, ModListEntryScope? scope) => new()
    {
        Name = source.Name,
        ModId = source.ModId,
        IsAddon = source.IsAddon,
        VersionId = source.VersionId,
        Version = source.Version,
        Guid = source.Guid,
        Folders = [.. source.Folders],
        FitOverride = source.FitOverride,
        Edition = source.Edition,
        AddedAt = source.AddedAt,
        Scope = scope,
    };

    // The same entry, stamped as put on the list at `at`.
    public static ModListEntry Added(ModListEntry source, DateTimeOffset at) => new()
    {
        Name = source.Name,
        ModId = source.ModId,
        IsAddon = source.IsAddon,
        VersionId = source.VersionId,
        Version = source.Version,
        Guid = source.Guid,
        Folders = [.. source.Folders],
        FitOverride = source.FitOverride,
        Edition = source.Edition,
        AddedAt = at,
        Scope = source.Scope,
    };
}
