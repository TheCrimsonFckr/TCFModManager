using TCFModManager.Core.Models;
using TCFModManager.Core.Services;

namespace TCFModManager.App.Services;

//
// The mods and addons the user follows (OPEN-87 Part D) - read from settings.json once, written back
// on every change. Followed and unfollowed from Browse's and Installed's right-click menus, the
// details dialogs and Options; read by both pages' Mods you follow filter and the update watcher.
//
// Following and ignoring rule each other out (D-Q7): following an ignored mod stops ignoring it, and
// ignoring a followed mod stops following it (IgnoredMods.Set). Each caller says so on its status line.
//
public sealed class FollowedMods
{
    private readonly SettingsService _settings = new();
    private List<FollowedMod> _all;

    public FollowedMods()
    {
        _all = [.. _settings.Load().FollowedMods];
    }

    // Raised on the UI thread after anything was followed, unfollowed or checked.
    public event EventHandler? Changed;

    public IReadOnlyList<FollowedMod> All => _all;

    public bool IsFollowing(int id, bool isAddon) => _all.Any(f => f.Id == id && f.IsAddon == isAddon);

    // Mods with a followed addon, so Browse's filter shows the mod the addon belongs to.
    public IReadOnlySet<int> ModsWithFollowedAddons() =>
        _all.Where(f => f.IsAddon)
            .Select(f => AppServices.Addons.ById(f.Id)?.ModId)
            .OfType<int>()
            .ToHashSet();

    //
    // Follows or unfollows. Following needs the newest release known for it now, so its back
    // catalogue is never news (D-Q3). Returns true when following a mod also stopped ignoring it.
    //
    public bool Set(int id, bool isAddon, string? name, bool follow, string? newestNow = null)
    {
        if (follow == IsFollowing(id, isAddon)) return false;

        if (follow)
        {
            _all = [.. _all, new FollowedMod
            {
                Id = id,
                IsAddon = isAddon,
                Name = name,
                FollowedAt = DateTimeOffset.Now,
                LastSeenVersion = newestNow,
            }];
        }
        else
        {
            _all = [.. _all.Where(f => !(f.Id == id && f.IsAddon == isAddon))];
        }

        Save();
        AppLog.Info("Following", $"{(follow ? "following" : "stopped following")} {(isAddon ? "addon" : "mod")} {name} ({id}){(follow ? $", newest now {newestNow ?? "none for this SPT"}" : "")}");

        var unignored = follow && AppServices.Ignored.IsIgnored(id, isAddon);
        if (unignored) AppServices.Ignored.Set(id, name, ignore: false, isAddon);

        Changed?.Invoke(this, EventArgs.Empty);
        return unignored;
    }

    public bool Toggle(int id, bool isAddon, string? name, string? newestNow) =>
        Set(id, isAddon, name, !IsFollowing(id, isAddon), newestNow);

    // The update watcher's answer: last seen versions moved on, names refreshed, gone ones marked.
    public void Replace(IReadOnlyList<FollowedMod> checkedList)
    {
        var byKey = checkedList.ToDictionary(f => (f.Id, f.IsAddon));
        _all = [.. _all.Select(f => byKey.GetValueOrDefault((f.Id, f.IsAddon), f))];
        Save();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Save()
    {
        var settings = _settings.Load();
        settings.FollowedMods = [.. _all];
        _settings.Save(settings);
    }
}
