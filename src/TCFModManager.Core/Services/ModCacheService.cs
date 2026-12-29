using TCFModManager.Core.SpModApi;
using TCFModManager.Core.Models;

namespace TCFModManager.Core.Services;

// 
// Fetches the entire sp-mod.com catalog page by page. Caching/reuse of the result is the caller's
// responsibility; this just performs the paginated fetch.
// 
public sealed class ModCacheService(SpModApiClient spModApi)
{
    public async Task<CatalogRead<Mod>> FetchAllAsync(
        IProgress<(int Loaded, int? Total)>? progress = null,
        CancellationToken ct = default,
        IProgress<TimeSpan>? waiting = null)
    {
        var dropped = 0;
        var pages = Pages(page => Query(page), ct, fresh =>
        {
            var kept = fresh.Where(StillRunsOnASupportedRelease).ToList();
            dropped += fresh.Count - kept.Count;
            return kept;
        });

        var read = await pages.ReadAsync(progress, waiting, ct).ConfigureAwait(false);
        AppLog.Info("Catalog", $"fetched {read.Listings.Count} mod(s); dropped {dropped} below SPT {SptReleases.Floor}; sp-mod's copy was {read.Age?.TotalSeconds:F0}s old");
        return read;
    }

    //
    // OPEN-88 O8: only the listings sp-mod says changed since the day before since - publishing a
    // version moves a listing's updated_at. Below-floor listings are kept in the answer, so a caller
    // merging them can take out a listing that no longer reaches the floor.
    //
    public async Task<CatalogRead<Mod>> FetchChangedSinceAsync(DateTimeOffset since, CancellationToken ct = default)
    {
        var days = CatalogPages<Mod>.DaysFrom(since);
        var read = await Pages(page => Query(page, updatedBetween: days), ct, moves: true).ReadAsync(null, null, ct).ConfigureAwait(false);
        AppLog.Info("Catalog", $"fetched {read.Listings.Count} mod(s) updated {days}; sp-mod's copy was {read.Age?.TotalSeconds:F0}s old");
        return read;
    }

    //
    // OPEN-102 Q11: the newest listings, a page at a time, down to the first one last updated before
    // since. since is by sp-mod's clock. Below-floor listings are kept in the answer here too.
    //
    public async Task<CatalogRead<Mod>> FetchNewestAsync(
        DateTimeOffset since, CancellationToken ct = default, IProgress<TimeSpan>? waiting = null)
    {
        var pages = Pages(page => Query(page, sort: "-updated_at"), ct, moves: true, isEnough: page => page.Any(m => m.UpdatedAt < since));
        var read = await pages.ReadAsync(null, waiting, ct).ConfigureAwait(false);
        AppLog.Info("Catalog", $"fetched the {read.Listings.Count} mod(s) updated last, back past {since:yyyy-MM-dd HH:mm}Z; sp-mod's copy was {read.Age?.TotalSeconds:F0}s old");
        return read;
    }

    private static ModsQuery Query(int page, string sort = "created_at", string? updatedBetween = null) => new()
    {
        // "versions" ensures each cached mod carries its latest version's SPT
        // constraint/release number, used by Browse cards and the version filter.
        Include = "category,versions",
        Sort = sort,
        Page = page,
        PerPage = CatalogPages<Mod>.PageSize,
        FilterUpdatedBetween = updatedBetween,
    };

    private CatalogPages<Mod> Pages(
        Func<int, ModsQuery> query,
        CancellationToken ct,
        Func<List<Mod>, IEnumerable<Mod>>? keep = null,
        bool moves = false,
        Func<List<Mod>, bool>? isEnough = null) =>
        new(spModApi, "Catalog", page => spModApi.GetModsAsync(query(page), ct), m => m.Id)
        {
            Moves = moves,
            IsEnough = isEnough,
            Keep = fresh =>
            {
                foreach (var version in fresh.SelectMany(m => m.Versions ?? []))
                    if (version.Builds is not { Count: > 1 }) version.Builds = null;

                return keep is null ? fresh : keep(fresh);
            },
        };

    // 
    // Whether any of a mod's cached versions targets an SPT release at or above
    // <see cref="SptReleases.Floor"/>. Mods that only ever supported older releases are left out of
    // the catalog: nobody can install them, and they only pad out search and the version filter.
    // 
    public static bool StillRunsOnASupportedRelease(Mod mod)
    {
        var versions = mod.Versions ?? [];
        if (versions.Count == 0) return true;

        return SptReleases.ReachesFloor(versions.Select(v => v.SptVersionConstraint));
    }
}
