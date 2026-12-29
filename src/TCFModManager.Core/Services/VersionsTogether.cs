using System.Globalization;
using System.Net.Http;
using TCFModManager.Core.Models;
using TCFModManager.Core.SpModApi;

namespace TCFModManager.Core.Services;

//
// The releases of several mods about to be downloaded, read 50 mods at a time when the first of them
// is needed (OPEN-102 F23). A release that isn't among a mod's newest is looked up by itself.
//
public sealed class VersionsTogether(SpModApiClient api, IEnumerable<int> modIds)
{
    private const int BatchSize = 50;

    private readonly int[][] _batches = [.. modIds.Distinct().Chunk(BatchSize)];
    private readonly Dictionary<int, IReadOnlyList<ModVersion>> _read = [];
    private readonly SemaphoreSlim _reading = new(1, 1);

    public async Task<ModVersion?> FindAsync(int modId, string version, IProgress<TimeSpan>? waiting = null, CancellationToken ct = default)
    {
        if (_batches.FirstOrDefault(b => b.Contains(modId)) is { Length: > 1 } batch
            && await NewestOfAsync(modId, batch, waiting, ct).ConfigureAwait(false) is { } newest
            && newest.FirstOrDefault(v => string.Equals(v.Version, version, StringComparison.Ordinal)) is { Link: not null } found)
            return found;

        return await api.FindModVersionAsync(modId.ToString(CultureInfo.InvariantCulture), version, ct, waiting).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<ModVersion>?> NewestOfAsync(int modId, int[] batch, IProgress<TimeSpan>? waiting, CancellationToken ct)
    {
        await _reading.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_read.TryGetValue(modId, out var known)) return known;

            var page = await SpModRateLimit.RetryingAsync(() => api.GetModReleasesAsync(new ModsQuery
            {
                FilterId = string.Join(',', batch.Select(i => i.ToString(CultureInfo.InvariantCulture))),
                FilterIncludeLegacy = true,
                Include = "versions",
                PerPage = BatchSize,
            }, ct), "FindModVersion", ct, waiting, api.Traffic.Clock).ConfigureAwait(false);

            foreach (var id in batch) _read[id] = [];
            foreach (var mod in page.Data) _read[mod.Id] = mod.Versions ?? [];
            return _read[modId];
        }
        catch (Exception ex) when (ex is (SpModApiException and not SpModApiRateLimitedException) or HttpRequestException)
        {
            AppLog.Warn("Downloads", $"couldn't read the releases of {batch.Length} mod(s) together: {ex.Message}");
            foreach (var id in batch) _read[id] = [];
            return null;
        }
        finally
        {
            _reading.Release();
        }
    }
}
