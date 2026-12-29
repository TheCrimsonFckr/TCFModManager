using TCFModManager.Core.Models;

namespace TCFModManager.Core.Services;

// 
// Persists the addon catalog fetched by AddonCacheService to disk, so it doesn't need to be
// re-fetched on every launch. Mirrors ModCacheStore.
// 
public sealed class AddonCacheStore
{
    // Bump if Addon's shape changes in a way that makes an old cache file unsafe to trust.
    // A mismatched version is treated as "no cache".
    private const int SchemaVersion = 1;

    private readonly JsonFile<CachedAddons> _file =
        new(Path.Combine(AppPaths.DataDirectory, "addonCache.json"), JsonFileOptions.Indented, preserveDamaged: false);

    public sealed class CachedAddons
    {
        public int SchemaVersion { get; set; }
        public DateTimeOffset FetchedAt { get; set; }

        // When sp-mod was last asked for the addons, or for those that changed.
        public DateTimeOffset? ReadAt { get; set; }

        // When all of them were last read.
        public DateTimeOffset? FullReadAt { get; set; }

        public List<Addon> Addons { get; set; } = [];
    }

    public CachedAddons? Load()
    {
        var data = _file.Read();
        if (data is null || data.SchemaVersion != SchemaVersion || data.Addons.Count == 0) return null;
        data.Addons = data.Addons.DistinctBy(a => a.Id).ToList();
        return data;
    }

    public void Save(IReadOnlyList<Addon> addons, DateTimeOffset? readAt = null, DateTimeOffset? fullReadAt = null)
    {
        try
        {
            var data = new CachedAddons
            {
                SchemaVersion = SchemaVersion,
                FetchedAt = DateTimeOffset.UtcNow,
                ReadAt = readAt,
                FullReadAt = fullReadAt,
                Addons = addons.ToList(),
            };

            _file.Write(data);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A cache that can't be written just means the next launch refetches.
            AppLog.Warn("Addons", $"couldn't write the addon cache: {ex.Message}");
        }
    }
}
