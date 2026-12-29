using TCFModManager.Core.Models;
using TCFModManager.Core.SpModApi;

namespace TCFModManager.Core.Services;

//
// Checks sp-mod.com for a newer release of this app.
//
// This reads the app's own public mod listing (SelfMod.ModId) through the same read-only
// /api/v0 endpoints Browse uses for every other mod. There is no private channel, no separate
// release feed and no direct-from-GitHub fetch: an update exists here exactly when a version has
// been published on sp-mod.com, and the file it downloads is the one that listing's own download
// link resolves to.
//
public sealed class AppUpdateService(SpModApiClient spModApi)
{
    // Plenty for a listing that has published five versions in its lifetime, and small enough that
    // this stays one page. Newest-first ordering is requested as well, so even a listing that
    // outgrows this still has its newest release on the page that gets fetched.
    private const int VersionsToInspect = 25;

    //
    // Returns the newest published version of this app alongside the running one, or null if the
    // listing carries no parsable version at all. A result whose IsUpdate is false means the check
    // ran fine and there's nothing newer - callers distinguish that from a failed check, which
    // surfaces as an exception.
    //
    public async Task<AppUpdateInfo?> CheckAsync(CancellationToken ct = default)
    {
        var currentVersion = AppVersion.Current;

        // /mod/{id}/versions rather than /mod/{id}?include=versions: the embedded summaries the
        // latter returns are mapped to ModVersionSummary, which has no download link, changelog or
        // content length on it. All three are needed here.
        var versions = await spModApi
            .GetModVersionsAsync(
                SelfMod.ModId,
                new ModVersionsQuery { Sort = "-published_at", PerPage = VersionsToInspect },
                ct)
            .ConfigureAwait(false);

        // Ordered by version number rather than by publish date, so a corrective re-publish of an
        // older release can't present itself as the newest one.
        var newest = versions.Data
            .Select(v => (Version: v, Parsed: SemanticVersion.TryParse(v.Version, out var p) ? p : null))
            .Where(x => x.Parsed is not null)
            .OrderByDescending(x => x.Parsed!.Value)
            .Select(x => x.Version)
            .FirstOrDefault();

        if (newest is null)
        {
            AppLog.Info("AppUpdate", $"listing {SelfMod.ModId} returned no parsable version; running {currentVersion}");
            return null;
        }

        var changeKind = SemanticVersion.Classify(currentVersion, newest.Version);

        var update = new AppUpdateInfo
        {
            CurrentVersion = currentVersion,
            LatestVersion = newest.Version ?? "unknown",
            ChangeKind = changeKind,
            DownloadUrl = newest.Link,
            ModPageUrl = SelfMod.ModPageUrl,
            Changelog = newest.Description,
            DownloadSizeBytes = newest.ContentLength,
            PublishedAt = newest.PublishedAt,
            Releases = ToReleases(versions.Data),
        };

        AppLog.Info("AppUpdate", $"running {currentVersion}, newest published {newest.Version} ({changeKind?.ToString() ?? "unknown"}{(update.IsRequired ? ", required" : "")})");
        return update;
    }

    // One published version by its number, to put in whether or not it is newer. Null when it isn't listed.
    public async Task<AppUpdateInfo?> FindAsync(string version, CancellationToken ct = default)
    {
        var found = await spModApi.FindModVersionAsync(SelfMod.ModId, version, ct).ConfigureAwait(false);
        if (found is null) return null;

        return new AppUpdateInfo
        {
            CurrentVersion = AppVersion.Current,
            LatestVersion = found.Version!,
            ChangeKind = SemanticVersion.Classify(AppVersion.Current, found.Version),
            DownloadUrl = found.Link,
            ModPageUrl = SelfMod.ModPageUrl,
            Changelog = found.Description,
            DownloadSizeBytes = found.ContentLength,
            PublishedAt = found.PublishedAt,
        };
    }

    // Newest version number first; a version that doesn't parse goes after those that do.
    public static IReadOnlyList<AppRelease> ToReleases(IEnumerable<ModVersion> versions) =>
    [
        .. versions
            .Where(v => !string.IsNullOrWhiteSpace(v.Version))
            .DistinctBy(v => v.Version, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(v => SemanticVersion.TryParse(v.Version, out var parsed) ? parsed : (SemanticVersion?)null)
            .ThenByDescending(v => v.PublishedAt)
            .Select(v => new AppRelease(v.Version!, v.PublishedAt, string.IsNullOrWhiteSpace(v.Description) ? null : v.Description)),
    ];
}
