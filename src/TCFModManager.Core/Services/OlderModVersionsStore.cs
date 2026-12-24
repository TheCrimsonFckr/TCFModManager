using TCFModManager.Core.Models;

namespace TCFModManager.Core.Services;

//
// The releases further back than the catalog's embedded versions that run on the installed SPT, kept
// in Data\olderModVersions.json for KeptFor and dropped when the installed SPT version changes.
//
public sealed class OlderModVersionsStore(string? filePath = null)
{
    public static readonly TimeSpan KeptFor = TimeSpan.FromDays(3);

    // How many versions sp-mod embeds in a catalog listing.
    public const int EmbeddedVersions = 10;

    private const int MaxKept = 5;

    private readonly JsonFile<Saved> _file =
        new(filePath ?? Path.Combine(AppPaths.DataDirectory, "olderModVersions.json"), preserveDamaged: false);

    public sealed class Saved
    {
        public string? SptVersion { get; set; }
        public Dictionary<int, Entry> Mods { get; set; } = [];
    }

    public sealed class Entry
    {
        public DateTimeOffset CheckedAt { get; set; }
        public List<ModVersionSummary> Fitting { get; set; } = [];
    }

    public Dictionary<int, Entry> Load(string sptVersion, DateTimeOffset now)
    {
        Saved? saved;
        try
        {
            saved = _file.Read();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("Catalog", $"couldn't read {_file.FilePath}: {ex.Message}");
            return [];
        }

        if (saved is null || !string.Equals(saved.SptVersion, sptVersion, StringComparison.OrdinalIgnoreCase)) return [];

        return saved.Mods
            .Where(p => now - p.Value.CheckedAt < KeptFor)
            .ToDictionary(p => p.Key, p => p.Value);
    }

    public void Save(string sptVersion, IReadOnlyDictionary<int, Entry> mods)
    {
        try
        {
            _file.Write(new Saved { SptVersion = sptVersion, Mods = mods.ToDictionary(p => p.Key, p => p.Value) });
        }
        catch (IOException ex)
        {
            AppLog.Warn("Catalog", $"couldn't save {_file.FilePath}: {ex.Message}");
        }
    }

    public static bool MayHideOlder(Mod mod, string sptVersion) =>
        mod.Versions is { Count: >= EmbeddedVersions } versions
        && !versions.Any(v => SptVersionMatcher.IsSatisfiedBy(v.SptVersionConstraint, sptVersion) == true);

    public static List<ModVersionSummary> Fitting(IEnumerable<ModVersion> versions, string sptVersion) =>
    [
        .. NewestFittingVersion.Newest(
                versions.Where(v => SptVersionMatcher.IsSatisfiedBy(v.SptVersionConstraint, sptVersion) == true),
                v => v.PublishedAt,
                v => v.Version)
            .Take(MaxKept)
            .Select(v => new ModVersionSummary
            {
                Id = v.Id,
                Version = v.Version,
                SptVersionConstraint = v.SptVersionConstraint,
                Downloads = v.Downloads,
                PublishedAt = v.PublishedAt,
                CreatedAt = v.CreatedAt,
                FikaCompatibility = v.FikaCompatibility,
            }),
    ];
}
