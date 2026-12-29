using TCFModManager.Core.SpModApi;
using TCFModManager.Core.Models;

namespace TCFModManager.Core.Services;

// 
// Fetches every addon published on sp-mod.com page by page. Caching/reuse of the result is the
// caller's responsibility; this just performs the paginated fetch.
// 
public sealed class AddonCacheService(SpModApiClient spModApi)
{
    public async Task<CatalogRead<Addon>> FetchAllAsync(
        IProgress<(int Loaded, int? Total)>? progress = null,
        CancellationToken ct = default,
        IProgress<TimeSpan>? waiting = null)
    {
        var read = await Pages(null, ct).ReadAsync(progress, waiting, ct).ConfigureAwait(false);
        AppLog.Info("Addons", $"fetched {read.Listings.Count} addon(s)");
        return read;
    }

    // OPEN-102 Q11: only the addons changed since the day before since. By date, as sp-mod doesn't
    // sort addons by when they were updated.
    public async Task<CatalogRead<Addon>> FetchChangedSinceAsync(
        DateTimeOffset since, CancellationToken ct = default, IProgress<TimeSpan>? waiting = null)
    {
        var days = CatalogPages<Addon>.DaysFrom(since);
        var read = await Pages(days, ct).ReadAsync(null, waiting, ct).ConfigureAwait(false);
        AppLog.Info("Addons", $"fetched {read.Listings.Count} addon(s) updated {days}");
        return read;
    }

    private CatalogPages<Addon> Pages(string? updatedBetween, CancellationToken ct) =>
        new(
            spModApi,
            "Addons",
            page => spModApi.GetAddonsAsync(
                new AddonsQuery
                {
                    // Each addon's latest versions carry the download link, size and the
                    // parent-mod constraint, so the whole install path works off this one fetch.
                    Include = "versions",
                    Sort = "created_at",
                    Page = page,
                    PerPage = CatalogPages<Addon>.PageSize,
                    FilterUpdatedBetween = updatedBetween,
                },
                ct),
            a => a.Id)
        {
            Moves = updatedBetween is not null,
        };
}
