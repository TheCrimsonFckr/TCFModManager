using System.Globalization;
using TCFModManager.Core.Models;
using TCFModManager.Core.SpModApi;

namespace TCFModManager.Core.Services;

//
// Reads an sp-mod listing page by page, for the mod and addon catalogs. A page sp-mod refuses (429)
// or fails to send is asked for again a few times, then the whole read gives up.
//
internal sealed class CatalogPages<T>(SpModApiClient api, string area, Func<int, Task<PagedResult<T>>> ask, Func<T, int> id)
{
    public const int PageSize = 50; // sp-mod.com API's per_page max.

    // From one page's start to the next: 25 in 10 seconds, where sp-mod allows 40 for the whole app.
    private static readonly TimeSpan Spacing = TimeSpan.FromMilliseconds(400);

    // sp-mod filters by whole days: from the day before since to tomorrow.
    public static string DaysFrom(DateTimeOffset since) => string.Create(
        CultureInfo.InvariantCulture, $"{since.UtcDateTime.AddDays(-1):yyyy-MM-dd},{DateTime.UtcNow.AddDays(1):yyyy-MM-dd}");

    // Picks the listings of a page that go in the answer. Every one, when left out.
    public Func<List<T>, IEnumerable<T>>? Keep { get; init; }

    // Whether a page goes back far enough to stop there. Every page is read, when left out.
    public Func<List<T>, bool>? IsEnough { get; init; }

    // The listings move from page to page as they change, so a page from an older copy than the one
    // before it can leave some out.
    public bool Moves { get; init; }

    // Two copies made in the same moment can be a second apart by their headers.
    private static readonly TimeSpan SameMoment = TimeSpan.FromSeconds(2);

    public async Task<CatalogRead<T>> ReadAsync(
        IProgress<(int Loaded, int? Total)>? progress, IProgress<TimeSpan>? waiting, CancellationToken ct)
    {
        var clock = api.Traffic.Clock;
        var all = new List<T>();
        var seen = new HashSet<int>();
        var copies = new List<SpModCopy?>();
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
            copies.Add(result.Copy);

            var fresh = result.Data.Where(x => seen.Add(id(x))).ToList();
            all.AddRange(Keep is null ? fresh : Keep(fresh));
            progress?.Report((all.Count, result.Meta?.Total));

            var isLastPage = result.Data.Count < PageSize
                || (result.Meta is { } meta && meta.LastPage > 0 && page >= meta.LastPage);
            if (isLastPage || IsEnough?.Invoke(result.Data) == true) return new CatalogRead<T>(all, CompleteTo(copies), AgeOf(copies));

            page++;
            var rest = Spacing - clock.GetElapsedTime(started);
            if (rest > TimeSpan.Zero) await Task.Delay(rest, clock, ct).ConfigureAwait(false);
        }
    }

    private DateTimeOffset? CompleteTo(List<SpModCopy?> copies)
    {
        if (copies.Contains(null)) return null;
        if (Moves && copies.Zip(copies.Skip(1)).Any(p => p.Second!.MadeAt < p.First!.MadeAt - SameMoment)) return null;
        return copies.Min(c => c!.MadeAt);
    }

    private static TimeSpan? AgeOf(List<SpModCopy?> copies) => copies.Contains(null) ? null : copies.Max(c => c!.Age);
}
