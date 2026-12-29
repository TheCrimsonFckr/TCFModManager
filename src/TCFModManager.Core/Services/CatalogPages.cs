using System.Globalization;
using TCFModManager.Core.Models;
using TCFModManager.Core.SpModApi;

namespace TCFModManager.Core.Services;

//
// Reads an sp-mod listing page by page, for the mod and addon catalogs. A page sp-mod refuses (429)
// or fails to send is asked for again a few times, then the whole read gives up.
//
internal sealed class CatalogPages<T>(
    SpModApiClient api, string area, Func<int, Task<PagedResult<T>>> ask, Func<T, int> id, Func<T, DateTimeOffset?> updatedAt)
{
    public const int PageSize = 50; // sp-mod.com API's per_page max.

    // From one page's start to the next: 25 in 10 seconds, where sp-mod allows 40 for the whole app.
    private static readonly TimeSpan Spacing = TimeSpan.FromMilliseconds(400);

    // sp-mod filters by whole days: from the day before since to tomorrow.
    public static string DaysFrom(DateTimeOffset since) => string.Create(
        CultureInfo.InvariantCulture, $"{since.UtcDateTime.AddDays(-1):yyyy-MM-dd},{DateTime.UtcNow.AddDays(1):yyyy-MM-dd}");

    // Picks the listings of a page that go in the answer. Every one, when left out.
    public Func<List<T>, IEnumerable<T>>? Keep { get; init; }

    // For listings asked for by when they were updated, newest first: whether a page goes back far
    // enough to stop there. Every page is read, when left out.
    public Func<List<T>, bool>? IsEnough { get; init; }

    public async Task<CatalogRead<T>> ReadAsync(
        IProgress<(int Loaded, int? Total)>? progress, IProgress<TimeSpan>? waiting, CancellationToken ct)
    {
        var clock = api.Traffic.Clock;
        var all = new List<T>();
        var seen = new HashSet<int>();
        var newest = new List<DateTimeOffset?>();
        var page = 1;
        var failures = 0;

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            var started = clock.GetTimestamp();
            PagedResult<T> result;
            try
            {
                result = await SpModRateLimit.RetryingAsync(() => ask(page), area, ct, waiting, clock).ConfigureAwait(false);
            }
            catch (Exception ex) when (DownloadRetryPolicy.Default.PageDelay(ex, failures, ct) is { } wait)
            {
                failures++;
                AppLog.Warn(area, $"page {page} failed ({ex.Message}); asking again in {wait.TotalSeconds:F0}s");
                await Task.Delay(wait, clock, ct).ConfigureAwait(false);
                continue;
            }

            failures = 0;
            newest.Add(result.Data.Max(updatedAt));

            var fresh = result.Data.Where(x => seen.Add(id(x))).ToList();
            all.AddRange(Keep is null ? fresh : Keep(fresh));
            progress?.Report((all.Count, result.Meta?.Total));

            var isLastPage = result.Data.Count < PageSize
                || (result.Meta is { } meta && meta.LastPage > 0 && page >= meta.LastPage);
            if (isLastPage || IsEnough?.Invoke(result.Data) == true) return new CatalogRead<T>(all, CompleteTo(newest), newest.Max());

            page++;
            var rest = Spacing - clock.GetElapsedTime(started);
            if (rest > TimeSpan.Zero) await Task.Delay(rest, clock, ct).ConfigureAwait(false);
        }
    }

    //
    // A page has everything of its own up to the newest update on it at least. Each can be another
    // copy: read by when they were updated, a listing can move from a page to the next in between and
    // be on neither, so only one page is sure. In any other order it is complete to the page that
    // reaches least far.
    //
    private DateTimeOffset? CompleteTo(List<DateTimeOffset?> newest)
    {
        if (IsEnough is not null) return newest.Count == 1 ? newest[0] : null;
        return newest.Contains(null) ? null : newest.Min();
    }
}
