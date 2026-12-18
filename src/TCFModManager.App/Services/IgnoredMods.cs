using TCFModManager.Core.Models;
using TCFModManager.Core.Services;

namespace TCFModManager.App.Services;

//
// The sp-mod listings the user ignored (OPEN-30) - read from settings.json once, written back on
// every change. Ignored from a Browse card's right-click menu, un-ignored there or in Options; read
// by Browse, the Author page and the new-mod check. Mods and addons apart (OPEN-89 D13).
//
public sealed class IgnoredMods
{
    private readonly SettingsService _settings = new();
    private List<IgnoredMod> _all;

    public IgnoredMods()
    {
        _all = [.. _settings.Load().IgnoredMods];
    }

    // Raised on the UI thread after a mod was ignored or un-ignored.
    public event EventHandler? Changed;

    public IReadOnlyList<IgnoredMod> All => _all;

    // The ignored mods' ids.
    public IReadOnlySet<int> Ids => _all.Where(m => !m.IsAddon).Select(m => m.Id).ToHashSet();

    public bool IsIgnored(int id, bool isAddon = false) => _all.Any(m => m.Id == id && m.IsAddon == isAddon);

    public bool IsIgnored(ListingKey key) => IsIgnored(key.Id, key.IsAddon);

    // Returns true when ignoring the listing also stopped following it (OPEN-87 D-Q7).
    public bool Set(int id, string? name, bool ignore, bool isAddon = false)
    {
        if (ignore == IsIgnored(id, isAddon)) return false;

        if (ignore)
            _all = [.. _all, new IgnoredMod { Id = id, IsAddon = isAddon, Name = name, IgnoredAt = DateTimeOffset.Now }];
        else
            _all = [.. _all.Where(m => !(m.Id == id && m.IsAddon == isAddon))];

        var settings = _settings.Load();
        settings.IgnoredMods = [.. _all];
        _settings.Save(settings);

        AppLog.Info("Ignored", $"{(ignore ? "ignored" : "stopped ignoring")} {(isAddon ? "addon" : "mod")} {name} ({id})");

        var unfollowed = ignore && AppServices.FollowedMods.IsFollowing(id, isAddon);
        if (unfollowed) AppServices.FollowedMods.Set(id, isAddon, name, follow: false);

        Changed?.Invoke(this, EventArgs.Empty);
        return unfollowed;
    }
}
