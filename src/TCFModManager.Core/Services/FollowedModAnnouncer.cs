using TCFModManager.Core.Models;

namespace TCFModManager.Core.Services;

// A followed mod or addon with a release that is news, and that release's version.
public sealed record FollowedModRelease(int Id, bool IsAddon, string Name, string Version);

//
// OPEN-87 Part D: which followed mods and addons have news (D-Q2/D-Q3). Given their listings as
// sp-mod has them now, a mod is news when its newest release for this SPT is newer than the last one
// seen, an addon when its newest release is. Followed ones that are installed are left to the
// update notification (D-Q4) and those already gone from sp-mod are not looked at (D-Q9); one asked
// about that sp-mod no longer lists becomes Gone. Returns the news and the followed list as it now
// stands, last seen versions moved on.
//
public static class FollowedModAnnouncer
{
    public static string? NewestFor(Mod mod, string? sptVersion) =>
        NewestFittingVersion.Newest(mod.Versions ?? [], v => v.PublishedAt, v => v.Version)
            .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v.Version)
                && (string.IsNullOrWhiteSpace(sptVersion) || SptVersionMatcher.IsSatisfiedBy(v.SptVersionConstraint, sptVersion) == true))
            ?.Version;

    public static string? NewestFor(Addon addon) =>
        NewestFittingVersion.Newest(addon.Versions ?? [], v => v.PublishedAt, v => v.Version)
            .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v.Version))
            ?.Version;

    // The followed ones a check asks sp-mod about.
    public static IEnumerable<FollowedMod> ToCheck(IEnumerable<FollowedMod> followed, IReadOnlySet<(int Id, bool IsAddon)> installed) =>
        followed.Where(f => !f.Gone && !installed.Contains((f.Id, f.IsAddon)));

    public static (IReadOnlyList<FollowedModRelease> News, IReadOnlyList<FollowedMod> Followed) Pick(
        IReadOnlyList<FollowedMod> followed,
        IReadOnlySet<(int Id, bool IsAddon)> installed,
        IReadOnlyList<Mod> mods,
        IReadOnlyList<Addon> addons,
        string? sptVersion)
    {
        var modsById = mods.GroupBy(m => m.Id).ToDictionary(g => g.Key, g => g.First());
        var addonsById = addons.GroupBy(a => a.Id).ToDictionary(g => g.Key, g => g.First());
        var asked = ToCheck(followed, installed).Select(f => (f.Id, f.IsAddon)).ToHashSet();

        var news = new List<FollowedModRelease>();
        var result = new List<FollowedMod>(followed.Count);

        foreach (var f in followed)
        {
            if (!asked.Contains((f.Id, f.IsAddon)))
            {
                result.Add(f);
                continue;
            }

            string? name;
            string? newest;

            if (f.IsAddon)
            {
                if (!addonsById.TryGetValue(f.Id, out var addon))
                {
                    result.Add(Copy(f, gone: true));
                    continue;
                }

                name = addon.Name;
                newest = NewestFor(addon);
            }
            else
            {
                if (!modsById.TryGetValue(f.Id, out var mod))
                {
                    result.Add(Copy(f, gone: true));
                    continue;
                }

                name = mod.Name;
                newest = NewestFor(mod, sptVersion);
            }

            var copy = Copy(f, gone: false);
            if (!string.IsNullOrWhiteSpace(name)) copy.Name = name;

            if (newest is not null && (string.IsNullOrWhiteSpace(f.LastSeenVersion) || ModListPlanner.IsOlder(f.LastSeenVersion, newest)))
            {
                news.Add(new FollowedModRelease(f.Id, f.IsAddon, copy.Name ?? f.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), newest));
                copy.LastSeenVersion = newest;
            }

            result.Add(copy);
        }

        return (news, result);
    }

    private static FollowedMod Copy(FollowedMod f, bool gone) => new()
    {
        Id = f.Id,
        IsAddon = f.IsAddon,
        Name = f.Name,
        FollowedAt = f.FollowedAt,
        LastSeenVersion = f.LastSeenVersion,
        Gone = gone,
    };
}
