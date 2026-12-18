using TCFModManager.Core.Models;

namespace TCFModManager.Core.Services;

//
// OPEN-76 R15: which sp-mod mods and addons the signed-in user has endorsed, as last seen on each
// listing's page in the sp-mod actions pop-up. sp-mod's API has only counts, so a listing endorsed on
// the website is not known here until its pop-up loads.
//
// OPEN-89 D11: keyed on the listing, mod or addon. A schema 1 file (mods only) is read as mods.
//
public sealed class EndorsedModStore
{
    private const int SchemaVersion = 2;

    private readonly JsonFile<Stored> _file;

    private HashSet<ListingKey>? _keys;

    public EndorsedModStore() : this(Path.Combine(AppPaths.DataDirectory, "endorsedMods.json")) { }

    public EndorsedModStore(string filePath) => _file = new JsonFile<Stored>(filePath);

    // The listing whose state changed, or null when every listing's did.
    public event Action<ListingKey?>? Changed;

    private sealed class Stored
    {
        public int SchemaVersion { get; set; }
        public List<int> Endorsed { get; set; } = [];
        public List<int> Addons { get; set; } = [];
    }

    public bool Contains(int id, bool isAddon = false) => Keys().Contains(new ListingKey(id, isAddon));

    public void Set(int id, bool endorsed, bool isAddon = false)
    {
        var key = new ListingKey(id, isAddon);
        var keys = Keys();
        if (endorsed ? !keys.Add(key) : !keys.Remove(key)) return;

        Save(keys);
        Changed?.Invoke(key);
    }

    public void Clear()
    {
        var keys = Keys();
        if (keys.Count == 0) return;

        keys.Clear();
        Save(keys);
        Changed?.Invoke(null);
    }

    private HashSet<ListingKey> Keys()
    {
        if (_keys is not null) return _keys;

        try
        {
            var data = _file.Read();
            _keys = data?.SchemaVersion switch
            {
                1 => [.. data.Endorsed.Select(ListingKey.Mod)],
                SchemaVersion => [.. data.Endorsed.Select(ListingKey.Mod), .. data.Addons.Select(ListingKey.Addon)],
                _ => [],
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _keys = [];
        }

        return _keys;
    }

    private void Save(HashSet<ListingKey> keys)
    {
        try
        {
            _file.Write(new Stored
            {
                SchemaVersion = SchemaVersion,
                Endorsed = [.. keys.Where(k => !k.IsAddon).Select(k => k.Id).Order()],
                Addons = [.. keys.Where(k => k.IsAddon).Select(k => k.Id).Order()],
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("SpModActions", $"couldn't save endorsed listings: {ex.Message}");
        }
    }
}
