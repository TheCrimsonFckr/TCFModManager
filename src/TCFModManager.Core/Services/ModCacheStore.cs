using TCFModManager.Core.Models;

namespace TCFModManager.Core.Services;

// 
// Persists the full mod catalog fetched by ModCacheService to disk, so it doesn't need to be
// re-fetched on every launch.
// 
public sealed class ModCacheStore
{
    // Bump if Mod's shape changes in a way that makes an old cache file unsafe to trust.
    // A mismatched version is treated as "no cache".
    //
    // 2: Mod.EndorsementsCount added. Nothing here expires a cache on age, so a v1 file would keep
    //    being served indefinitely with the new field absent - every mod would read as 0
    //    endorsements and the "Most endorsed" sort would look broken rather than empty.
    private const int SchemaVersion = 2;

    private readonly JsonFile<CachedCatalog> _file =
        new(Path.Combine(AppPaths.DataDirectory, "modCache.json"), preserveDamaged: false);

    public sealed class CachedCatalog
    {
        public int SchemaVersion { get; set; }
        public DateTimeOffset FetchedAt { get; set; }

        // When the whole catalog was last read; FetchedAt can be a changes-only read since (OPEN-88 O8).
        public DateTimeOffset? FullReadAt { get; set; }

        // The moment, by sp-mod's clock, up to which its reads have left nothing out.
        public DateTimeOffset? CompleteTo { get; set; }

        public List<Mod> Mods { get; set; } = [];
    }

    public CachedCatalog? Load()
    {
        var data = _file.Read();
        if (data is null || data.SchemaVersion != SchemaVersion || data.Mods.Count == 0) return null;
        data.Mods = data.Mods.DistinctBy(m => m.Id).ToList();
        return data;
    }

    public void Save(IReadOnlyList<Mod> mods, DateTimeOffset fetchedAt, DateTimeOffset fullReadAt, DateTimeOffset? completeTo)
    {
        try
        {
            var data = new CachedCatalog
            {
                SchemaVersion = SchemaVersion,
                FetchedAt = fetchedAt,
                FullReadAt = fullReadAt,
                CompleteTo = completeTo,
                Mods = mods.ToList(),
            };
            _file.Write(data);
        }
        catch (IOException)
        {
            // A failed cache write just means the next launch does a full live fetch again.
        }
    }
}
