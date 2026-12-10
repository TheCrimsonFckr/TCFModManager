namespace TCFModManager.Core.Services;

//
// OPEN-91: the immediate dependencies sp-mod lists for each installed mod version, keyed by
// "modId:version". Kept in data\spModDependencies.json.
//
public sealed class ListedDependencyStore
{
    private const int SchemaVersion = 1;

    private readonly JsonFile<Cached> _file =
        new(Path.Combine(AppPaths.DataDirectory, "spModDependencies.json"), preserveDamaged: false);

    public sealed class Dependency
    {
        public int ModId { get; set; }
        public string? Guid { get; set; }
        public string? Name { get; set; }
    }

    public sealed class Entry
    {
        public DateTimeOffset CheckedAt { get; set; }
        public List<Dependency> Dependencies { get; set; } = [];
    }

    private sealed class Cached
    {
        public int SchemaVersion { get; set; }
        public Dictionary<string, Entry> Entries { get; set; } = [];
    }

    public static string Key(int modId, string version) =>
        $"{modId.ToString(System.Globalization.CultureInfo.InvariantCulture)}:{version}";

    public Dictionary<string, Entry> Load()
    {
        try
        {
            var data = _file.Read();
            if (data is null || data.SchemaVersion != SchemaVersion) return new(StringComparer.OrdinalIgnoreCase);
            return new(data.Entries, StringComparer.OrdinalIgnoreCase);
        }
        catch (IOException)
        {
            return new(StringComparer.OrdinalIgnoreCase);
        }
    }

    public void Save(IReadOnlyDictionary<string, Entry> entries)
    {
        try
        {
            _file.Write(new Cached
            {
                SchemaVersion = SchemaVersion,
                Entries = entries.ToDictionary(kvp => kvp.Key, kvp => kvp.Value),
            });
        }
        catch (IOException ex)
        {
            AppLog.Warn("Dependencies", $"couldn't save {_file.FilePath}: {ex.Message}");
        }
    }
}
