using TCFModManager.Core.Models;

namespace TCFModManager.Core.Services;

//
// Puts what a read of sp-mod brought into the catalog the app holds. sp-mod's answers can be saved
// copies, so a listing is never replaced by an older one of itself.
//
public static class CatalogMerge
{
    // Released counts the replaced listings whose releases changed, Older the ones left as they were.
    public sealed record Result<T>(List<T> Listings, int Replaced, int Released, int Added, int Dropped, int Older)
    {
        public bool Changed => Released + Added + Dropped > 0;
    }

    private sealed record Kind<T>(Func<T, int> Id, Func<T, DateTimeOffset?> UpdatedAt, Func<T, string> Releases, Func<T, bool> Belongs)
    {
        public bool IsOlder(T listing, T held) => UpdatedAt(listing) is { } read && UpdatedAt(held) is { } known && read < known;
    }

    private static readonly Kind<Mod> Mods = new(m => m.Id, m => m.UpdatedAt, ReleasesOf, ModCacheService.StillRunsOnASupportedRelease);

    private static readonly Kind<Addon> Addons = new(a => a.Id, a => a.UpdatedAt, ReleasesOf, _ => true);

    public static string ReleasesOf(Mod mod) =>
        InAnyOrder((mod.Versions ?? []).Select(v => $"{v.Id}:{v.Version}:{v.SptVersionConstraint}:{Builds(v)}"));

    // A listing read by itself has the one file of a one-file release; the catalog leaves that out.
    private static int Builds(ModVersionSummary version) => version.Builds is { Count: > 1 } builds ? builds.Count : 0;

    public static string ReleasesOf(Addon addon) =>
        InAnyOrder((addon.Versions ?? []).Select(v => $"{v.Id}:{v.Version}"));

    // Two releases with the same version number swap places from one answer to the next.
    private static string InAnyOrder(IEnumerable<string> releases) => string.Join(',', releases.Order(StringComparer.Ordinal));

    // Listings that changed: replaced where they are held, added where they aren't, and taken out where
    // a mod no longer reaches the SPT floor. The rest stay.
    public static Result<Mod> Changes(IReadOnlyList<Mod> held, IReadOnlyList<Mod> read) => Merge(Mods, held, read, _ => true);

    public static Result<Addon> Changes(IReadOnlyList<Addon> held, IReadOnlyList<Addon> read) => Merge(Addons, held, read, _ => true);

    // How far behind the site a saved copy may be.
    private static readonly TimeSpan MayLag = TimeSpan.FromDays(1);

    // Everything sp-mod lists. A held listing it doesn't have is gone, unless it changed so lately that
    // the copy may be too old to have it.
    public static Result<Mod> Whole(IReadOnlyList<Mod> held, CatalogRead<Mod> read) => Whole(Mods, held, read);

    public static Result<Addon> Whole(IReadOnlyList<Addon> held, CatalogRead<Addon> read) => Whole(Addons, held, read);

    // Only the listings that are held, and whose releases changed.
    public static Result<Mod> Known(IReadOnlyList<Mod> held, IReadOnlyList<Mod> read) => Known(Mods, held, read);

    public static Result<Addon> Known(IReadOnlyList<Addon> held, IReadOnlyList<Addon> read) => Known(Addons, held, read);

    private static Result<T> Whole<T>(Kind<T> kind, IReadOnlyList<T> held, CatalogRead<T> read) =>
        Merge(kind, held, read.Listings, listing => read.Newest is { } newest && kind.UpdatedAt(listing) > newest - MayLag);

    private static Result<T> Known<T>(Kind<T> kind, IReadOnlyList<T> held, IReadOnlyList<T> read)
    {
        var known = held.GroupBy(kind.Id).ToDictionary(g => g.Key, g => kind.Releases(g.First()));
        return Merge(kind, held, [.. read.Where(l => known.TryGetValue(kind.Id(l), out var releases) && releases != kind.Releases(l))], _ => true);
    }

    private static Result<T> Merge<T>(Kind<T> kind, IReadOnlyList<T> held, IReadOnlyList<T> read, Func<T, bool> staysWhenUnread)
    {
        var byId = read.GroupBy(kind.Id).ToDictionary(g => g.Key, g => g.Last());
        var merged = new List<T>(held.Count + read.Count);
        int replaced = 0, released = 0, dropped = 0, older = 0;

        foreach (var listing in held)
        {
            if (!byId.Remove(kind.Id(listing), out var fresh))
            {
                if (staysWhenUnread(listing)) merged.Add(listing);
                else dropped++;
                continue;
            }

            if (kind.IsOlder(fresh, listing))
            {
                older++;
                merged.Add(listing);
                continue;
            }

            if (!kind.Belongs(fresh))
            {
                dropped++;
                continue;
            }

            if (kind.Releases(fresh) != kind.Releases(listing)) released++;
            replaced++;
            merged.Add(fresh);
        }

        var added = byId.Values.Where(kind.Belongs).ToList();
        merged.AddRange(added);

        return new Result<T>(merged, replaced, released, added.Count, dropped, older);
    }
}
