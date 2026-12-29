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
        AppLog.Info("Catalog", $"fetched {read.Listings.Count} mod(s); dropped {dropped} below SPT {SptReleases.Floor}; newest update {read.Newest?.UtcDateTime:yyyy-MM-dd HH:mm}Z");
        return read;
    }

    //
    // OPEN-88 O8: only the listings sp-mod says changed since the day before since - publishing a
    // version moves a listing's updated_at. Below-floor listings are kept in the answer, so a caller
    // merging them can take out a listing that no longer reaches the floor.
    //
    public async Task<CatalogRead<Mod>> FetchChangedSinceAsync(
        DateTimeOffset since, CancellationToken ct = default, IProgress<TimeSpan>? waiting = null)
    {
        var days = CatalogPages<Mod>.DaysFrom(since);
        var read = await Pages(page => Query(page, updatedBetween: days), ct).ReadAsync(null, waiting, ct).ConfigureAwait(false);
        AppLog.Info("Catalog", $"fetched {read.Listings.Count} mod(s) updated {days}; newest update {read.Newest?.UtcDateTime:yyyy-MM-dd HH:mm}Z");
        return read;
    }

    //
    // OPEN-102 Q3 and Q11: what changed since, by sp-mod's clock. The 50 listings updated last are
    // enough when they go back past it. When they don't, the days since are read as well: page after
    // page of the newest can be different saved copies, with a listing missing in between. Below-floor
    // listings are kept in the answer here too.
    //
    public async Task<CatalogRead<Mod>> FetchNewestAsync(
        DateTimeOffset since, CancellationToken ct = default, IProgress<TimeSpan>? waiting = null)
    {
        var reaches = false;
        var newest = await Pages(page => Query(page, sort: "-updated_at"), ct, isEnough: page =>
        {
            reaches = page.Any(m => m.UpdatedAt < since);
            return true;
        }).ReadAsync(null, waiting, ct).ConfigureAwait(false);

        reaches |= newest.Listings.Count < CatalogPages<Mod>.PageSize;
        AppLog.Info("Catalog", $"fetched the {newest.Listings.Count} mod(s) updated last, {(reaches ? "back" : "not back")} past {since:yyyy-MM-dd HH:mm}Z; newest update {newest.Newest?.UtcDateTime:yyyy-MM-dd HH:mm}Z");
        if (reaches) return newest;

        var days = await FetchChangedSinceAsync(since, ct, waiting).ConfigureAwait(false);
        return new CatalogRead<Mod>(
            [.. newest.Listings.Concat(days.Listings).GroupBy(m => m.Id).Select(g => g.MaxBy(m => m.UpdatedAt ?? DateTimeOffset.MaxValue)!)],
            days.CompleteTo,
            newest.Newest > days.Newest || days.Newest is null ? newest.Newest : days.Newest);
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
        Func<List<Mod>, bool>? isEnough = null) =>
        new(spModApi, "Catalog", page => spModApi.GetModsAsync(query(page), ct), m => m.Id, m => m.UpdatedAt)
        {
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
