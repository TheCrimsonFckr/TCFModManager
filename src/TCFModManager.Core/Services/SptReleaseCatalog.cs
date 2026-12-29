using TCFModManager.Core.Models;
using TCFModManager.Core.SpModApi;

namespace TCFModManager.Core.Services;

// 
// The published SPT release list from sp-mod.com, cached to disk. Mod version constraints are
// resolved against this so the UI names releases that actually exist rather than the boundary
// versions the constraints are written in terms of.
// 
public sealed class SptReleaseCatalog(SpModApiClient api, Func<string?>? installedVersion = null)
{
    private const int SchemaVersion = 3;
    private const int PageSize = 50;

    // Refetched when the cached copy is older than this; the list changes only when SPT ships.
    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(1);

    private static readonly TimeSpan MinRetry = TimeSpan.FromHours(1);

    private readonly JsonFile<CachedReleases> _file =
        new(Path.Combine(AppPaths.DataDirectory, "sptVersions.json"), preserveDamaged: false);

    private readonly Lock _gate = new();
    private Task? _loading;

    private List<SptRelease> _releases = [];

    // Known releases at or above the floor, newest first. Empty until loaded.
    public IReadOnlyList<SptRelease> Releases => _releases;

    // The distinct major.minor lines, newest first. Drives Browse's version filter.
    public IReadOnlyList<(int Major, int Minor)> Lines { get; private set; } = [];

    private sealed class CachedReleases
    {
        public int SchemaVersion { get; set; }
        public DateTimeOffset FetchedAt { get; set; }
        public List<CachedRelease> Releases { get; set; } = [];
    }

    private sealed class CachedRelease
    {
        public string? Version { get; set; }
        public string? ColorClass { get; set; }
    }

    // 
    // Loads from disk, refetching when the cache is missing or stale. A failed fetch keeps whatever
    // was cached, so the UI degrades to the last known list rather than to nothing.
    // 
    public Task EnsureLoadedAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (_loading is { IsCompleted: false } running) return ct.CanBeCanceled ? running.WaitAsync(ct) : running;
            _loading = LoadAsync(CancellationToken.None);
            return ct.CanBeCanceled ? _loading.WaitAsync(ct) : _loading;
        }
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        var cached = LoadFromDisk();
        if (cached is not null)
        {
            Apply(SptReleases.FromApi(cached.Releases.Select(r => new SptVersion { Version = r.Version, ColorClass = r.ColorClass })));
            var age = DateTimeOffset.UtcNow - cached.FetchedAt;
            var behindInstall = age >= MinRetry && SptReleases.IsBeyond(_releases, installedVersion?.Invoke());
            if (age < MaxAge && !behindInstall) return;
        }

        try
        {
            var fetched = await (cached is null ? FetchAllAsync(ct) : SpModTraffic.AutomaticAsync(() => FetchAllAsync(ct))).ConfigureAwait(false);
            if (fetched.Count == 0) return;

            Apply(fetched);
            SaveToDisk(fetched);
            AppLog.Info("SptReleases", $"fetched {_releases.Count} release(s); lines {string.Join(", ", Lines.Select(l => $"{l.Major}.{l.Minor}"))}");
        }
        catch (Exception ex) when (ex is SpModApiException or HttpRequestException or TaskCanceledException)
        {
            // Keep the cached list; the next launch tries again.
            AppLog.Warn("SptReleases", $"refresh failed, using {_releases.Count} cached release(s): {ex.Message}");
        }
    }

    private async Task<List<SptRelease>> FetchAllAsync(CancellationToken ct)
    {
        var all = new List<SptVersion>();
        var page = 1;

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            var result = await api
                .GetSptVersionsAsync(new SptVersionsQuery { Sort = "-version", Page = page, PerPage = PageSize }, ct)
                .ConfigureAwait(false);

            all.AddRange(result.Data);

            var isLastPage = result.Data.Count < PageSize
                || (result.Meta is { } meta && meta.LastPage > 0 && page >= meta.LastPage);
            if (isLastPage) break;

            page++;
        }

        return SptReleases.FromApi(all);
    }

    private void Apply(List<SptRelease> releases)
    {
        _releases = releases;
        Lines = SptReleases.Lines(_releases);
    }

    private CachedReleases? LoadFromDisk()
    {
        try
        {
            var data = _file.Read();
            if (data is null || data.SchemaVersion != SchemaVersion || data.Releases.Count == 0) return null;
            return data;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private void SaveToDisk(List<SptRelease> releases)
    {
        try
        {
            var data = new CachedReleases
            {
                SchemaVersion = SchemaVersion,
                FetchedAt = DateTimeOffset.UtcNow,
                Releases = releases.Select(r => new CachedRelease { Version = r.Label, ColorClass = r.ColorClass }).ToList(),
            };
            _file.Write(data);
        }
        catch (IOException)
        {
            // A failed write just means the next launch refetches.
        }
    }
}
