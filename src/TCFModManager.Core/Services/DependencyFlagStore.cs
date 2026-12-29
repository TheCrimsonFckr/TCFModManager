using TCFModManager.Core.Models;

namespace TCFModManager.Core.Services;

// 
// Persists "does this mod's latest version have dependencies" per mod id, so Browse's dependency
// badges can render from disk on a later launch instead of costing one sp-mod.com call per card.
// 
public sealed class DependencyFlagStore
{
    // Bump if Entry's shape changes in a way that makes an old file unsafe to trust.
    private const int SchemaVersion = 1;

    private readonly JsonFile<CachedFlags> _file =
        new(Path.Combine(AppPaths.DataDirectory, "dependencyFlags.json"), preserveDamaged: false);

    // One mod's cached answer, which holds until its listing changes. CheckedAt is the listing's own
    // UpdatedAt: the answer is about the newest release that listing had, and sp-mod's list can be
    // hours behind.
    public sealed class Entry
    {
        public bool HasDependencies { get; set; }
        public DateTimeOffset CheckedAt { get; set; }

        public static Entry For(Mod mod, bool hasDependencies) =>
            new() { HasDependencies = hasDependencies, CheckedAt = mod.UpdatedAt ?? DateTimeOffset.UtcNow };

        public bool HoldsFor(Mod mod) => mod.UpdatedAt is not { } updated || CheckedAt >= updated;
    }

    private sealed class CachedFlags
    {
        public int SchemaVersion { get; set; }
        public Dictionary<int, Entry> Flags { get; set; } = [];
    }

    // Reads the cached flags, or an empty dictionary when there's no usable file.
    public Dictionary<int, Entry> Load()
    {
        try
        {
            var data = _file.Read();
            if (data is null || data.SchemaVersion != SchemaVersion) return [];
            return data.Flags;
        }
        catch (IOException)
        {
            return [];
        }
    }

    public void Save(IReadOnlyDictionary<int, Entry> flags)
    {
        try
        {
            var data = new CachedFlags
            {
                SchemaVersion = SchemaVersion,
                Flags = flags.ToDictionary(kvp => kvp.Key, kvp => kvp.Value),
            };
            _file.Write(data);
        }
        catch (IOException)
        {
            // A failed write just means these flags get looked up again next launch.
        }
    }
}
