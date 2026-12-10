using TCFModManager.Core.Models;

namespace TCFModManager.Core.Services;

// OPEN-87 Part B: one install from a queue run, as a list sees it. Parent is the mod it was installed
// as a dependency of, when it was.
public sealed record ModListMove(
    int ModId,
    bool IsAddon,
    string Name,
    int? VersionId,
    string Version,
    string? Guid,
    IReadOnlyList<string> Folders,
    (int ModId, bool IsAddon)? Parent = null);

// One entry a follow moved or added.
public sealed record ModListFollowChange(int ModId, bool IsAddon, string Name, string? From, string To, bool Added);

public sealed record ModListFollowResult(IReadOnlyList<ModListEntry> Entries, IReadOnlyList<ModListFollowChange> Changes)
{
    public bool ChangedAnything => Changes.Count > 0;
}

//
// OPEN-87 Part B: a list following the installs of one queue run.
//
// An entry that names a version (B-Q6) moves to the version just installed when that is newer than
// the one it names. A dependency installed for a mod that moved here, and that the list doesn't name,
// joins the list with its parent's scope (B-Q7). Everything else about an entry is kept, as
// ModListRefresh keeps it.
//
public static class ModListFollow
{
    // B-Q2: only an install that moves forward from what was installed before counts. A first
    // install counts; Go back, Undo and Redownload of the same version don't.
    public static bool IsForward(string? previous, string installed) =>
        string.IsNullOrWhiteSpace(previous) || ModListPlanner.IsOlder(previous, installed);

    public static ModListFollowResult Apply(IReadOnlyList<ModListEntry> entries, IReadOnlyList<ModListMove> moves, DateTimeOffset now)
    {
        var byKey = new Dictionary<(int, bool), ModListMove>();
        foreach (var move in moves) byKey[(move.ModId, move.IsAddon)] = move;

        var result = new List<ModListEntry>(entries.Count);
        var changes = new List<ModListFollowChange>();
        var followed = new HashSet<(int, bool)>();

        foreach (var entry in entries)
        {
            if (entry.ModId is not { } id
                || entry.VersionId is null
                || !byKey.TryGetValue((id, entry.IsAddon), out var move)
                || !ModListPlanner.IsOlder(entry.Version, move.Version))
            {
                result.Add(entry);
                continue;
            }

            result.Add(Moved(entry, move));
            changes.Add(new ModListFollowChange(id, entry.IsAddon, entry.Name, entry.Version, move.Version, Added: false));
            followed.Add((id, entry.IsAddon));
        }

        var named = result.Where(e => e.ModId is not null).Select(e => (e.ModId!.Value, e.IsAddon)).ToHashSet();

        bool addedAny;
        do
        {
            addedAny = false;

            foreach (var move in byKey.Values)
            {
                if (move.Parent is not { } parent || !followed.Contains(parent) || named.Contains((move.ModId, move.IsAddon))) continue;

                var parentEntry = result.First(e => e.ModId == parent.ModId && e.IsAddon == parent.IsAddon);

                result.Add(new ModListEntry
                {
                    Name = move.Name,
                    ModId = move.ModId,
                    IsAddon = move.IsAddon,
                    VersionId = move.VersionId,
                    Version = move.Version,
                    Guid = string.IsNullOrWhiteSpace(move.Guid) ? null : move.Guid.Trim(),
                    Scope = parentEntry.Scope,
                    AddedAt = now,
                    Folders = Folders(move.Folders),
                });

                changes.Add(new ModListFollowChange(move.ModId, move.IsAddon, move.Name, null, move.Version, Added: true));
                named.Add((move.ModId, move.IsAddon));
                followed.Add((move.ModId, move.IsAddon));
                addedAny = true;
            }
        }
        while (addedAny);

        return new ModListFollowResult(changes.Count == 0 ? entries : ModListEntries.Sorted(result), changes);
    }

    private static ModListEntry Moved(ModListEntry entry, ModListMove move)
    {
        var folders = Folders(move.Folders);

        return new ModListEntry
        {
            Name = entry.Name,
            ModId = entry.ModId,
            IsAddon = entry.IsAddon,
            VersionId = move.VersionId,
            Version = move.Version,
            Guid = string.IsNullOrWhiteSpace(entry.Guid)
                ? (string.IsNullOrWhiteSpace(move.Guid) ? null : move.Guid.Trim())
                : entry.Guid,
            Scope = entry.Scope,
            FitOverride = entry.FitOverride,
            Edition = entry.Edition,
            AddedAt = entry.AddedAt,
            Folders = folders.Count > 0 ? folders : [.. entry.Folders],
            Configs = entry.Configs,
        };
    }

    private static List<string> Folders(IEnumerable<string> folders) =>
        folders
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Select(f => f.Trim().ToLowerInvariant())
            .Distinct()
            .ToList();
}
