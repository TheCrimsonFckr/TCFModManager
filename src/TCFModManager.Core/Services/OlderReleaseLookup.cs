using System.Globalization;
using TCFModManager.Core.Models;
using TCFModManager.Core.SpModApi;

namespace TCFModManager.Core.Services;

//
// Finds the releases for the installed SPT that are further back than a catalog listing goes. sp-mod
// is first asked which of the mods have one, 50 at a time, and then only those are read (OPEN-102 Q15).
//
public sealed class OlderReleaseLookup(SpModApiClient api)
{
    public const int BatchSize = 50;

    private const int PerPage = 50;

    //
    // What sp-mod's spt_version filter is given. It only knows the releases it has published, so any
    // other version asks for its whole line: that can name too many mods, never too few.
    //
    public static string FilterFor(string sptVersion, IReadOnlyList<SptRelease> published)
    {
        if (published.Any(r => string.Equals(r.Label, sptVersion, StringComparison.OrdinalIgnoreCase))) return sptVersion;

        var parsed = SptVersionMatcher.ParseVersion(sptVersion);
        return parsed is null ? sptVersion : string.Create(CultureInfo.InvariantCulture, $"~{parsed.Major}.{parsed.Minor}.0");
    }

    // The mods of a batch that have a release sp-mod's filter lets through.
    public async Task<HashSet<int>> HavingOneAsync(IReadOnlyCollection<int> modIds, string sptFilter, CancellationToken ct = default)
    {
        if (modIds.Count > BatchSize) throw new ArgumentOutOfRangeException(nameof(modIds));

        var page = await api.GetModsAsync(new ModsQuery
        {
            FilterId = string.Join(',', modIds.Select(i => i.ToString(CultureInfo.InvariantCulture))),
            FilterSptVersion = sptFilter,
            Fields = "id",
            PerPage = BatchSize,
        }, ct).ConfigureAwait(false);

        return [.. page.Data.Select(m => m.Id).Where(modIds.Contains)];
    }

    public async Task<List<ModVersionSummary>> FittingAsync(int modId, string sptVersion, CancellationToken ct = default)
    {
        var page = await api.GetModVersionsAsync(
            modId.ToString(CultureInfo.InvariantCulture), new ModVersionsQuery { Sort = "-version", PerPage = PerPage }, ct).ConfigureAwait(false);
        return OlderModVersionsStore.Fitting(page.Data, sptVersion);
    }
}
