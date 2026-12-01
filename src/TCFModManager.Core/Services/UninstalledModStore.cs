namespace TCFModManager.Core.Services;

//
// The mods and addons this install removed on purpose, so a list entry for one reads as removed
// rather than missing. A mod leaves the set when it is installed again, put back by Undo, or moved
// back a version.
//
public sealed class UninstalledModStore
{
    private const int SchemaVersion = 1;

    private readonly JsonFile<Stored> _file;
    private readonly object _gate = new();

    private HashSet<string>? _keys;

    public UninstalledModStore() : this(Path.Combine(AppPaths.DataDirectory, "uninstalledMods.json")) { }

    public UninstalledModStore(string filePath) => _file = new JsonFile<Stored>(filePath);

    private sealed class Stored
    {
        public int SchemaVersion { get; set; }
        public List<string> Removed { get; set; } = [];
    }

    public bool Contains(int modId, bool isAddon)
    {
        lock (_gate) return Keys().Contains(Key(modId, isAddon));
    }

    public void Add(int modId, bool isAddon) => Change(modId, isAddon, add: true);

    public void Forget(int modId, bool isAddon) => Change(modId, isAddon, add: false);

    private void Change(int modId, bool isAddon, bool add)
    {
        lock (_gate)
        {
            var keys = Keys();
            var key = Key(modId, isAddon);
            if (add ? !keys.Add(key) : !keys.Remove(key)) return;

            try
            {
                _file.Write(new Stored { SchemaVersion = SchemaVersion, Removed = [.. keys.Order(StringComparer.Ordinal)] });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("Remove", $"couldn't save the removed mods list: {ex.Message}");
            }
        }
    }

    private static string Key(int modId, bool isAddon) => (isAddon ? "addon:" : "mod:") + modId;

    private HashSet<string> Keys()
    {
        if (_keys is not null) return _keys;

        try
        {
            var data = _file.Read();
            _keys = data is null || data.SchemaVersion != SchemaVersion ? [] : [.. data.Removed];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _keys = [];
        }

        return _keys;
    }
}
