using System.Net.Http;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using TCFModManager.App.Localization;
using TCFModManager.Core.SpModApi;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;

namespace TCFModManager.App.ViewModels;

// Shared, app-lifetime cache of the sp-mod.com catalog, backed by ModCacheStore on disk with a background refresh. IsLoading/LoadedCount/TotalCount track live fetch progress.
public partial class ModCacheViewModel : LocalizedViewModel
{
    private readonly ModCacheService _cacheService = new(AppServices.SpModApi);
    private readonly ModCacheStore _store = new();
    private Task<List<Mod>>? _loadTask;

    private static readonly TimeSpan ReadAgainAfter = TimeSpan.FromMinutes(20);

    private static readonly TimeSpan FullReadEvery = TimeSpan.FromDays(1);

    private DateTimeOffset _catalogReadAt;
    private DateTimeOffset _fullReadAt;
    private DateTimeOffset _lastBackgroundStart;
    private Task? _backgroundRead;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private int _loadedCount;

    [ObservableProperty]
    private int _totalCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LastReadLabel))]
    private DateTimeOffset? _lastReadAt;

    public string? LastReadLabel => LastReadAt is { } at
        ? LocalizationService.Text(Strings.Installed_LastReadFormat, When(at.ToLocalTime()))
        : null;

    private static string When(DateTimeOffset at) =>
        at.Date == DateTimeOffset.Now.Date ? ClockText.Time(at) : ClockText.DateAndTime(at);

    public void MarkRead() => SetLastRead(DateTimeOffset.UtcNow);

    private void SetLastRead(DateTimeOffset at)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) LastReadAt = at;
        else dispatcher.BeginInvoke(() => LastReadAt = at);
    }

    public IReadOnlyList<Mod> AllMods { get; private set; } = [];

    public bool IsLoaded => _loadTask?.IsCompletedSuccessfully == true;

    // Loads the catalog (from disk if cached, otherwise a live fetch) on first call; later calls await the same task.
    //
    // A load that failed (offline, the site down) or was cancelled isn't kept: the next call tries
    // again, rather than every page staying empty until Refresh is pressed. The shared load isn't tied
    // to the first caller's token either - one page being left must not cancel it for the others; a
    // caller's token only stops that caller waiting.
    //
    public Task EnsureLoadedAsync(CancellationToken ct = default)
    {
        if (_loadTask is { IsFaulted: true } or { IsCanceled: true }) _loadTask = null;
        _loadTask ??= LoadAsync(CancellationToken.None);
        if (IsLoaded) ReadAgainIfOld();
        return ct.CanBeCanceled ? _loadTask.WaitAsync(ct) : _loadTask;
    }

    private void ReadAgainIfOld()
    {
        if (IsLoading || _backgroundRead is { IsCompleted: false }) return;

        var now = DateTimeOffset.UtcNow;
        if (now - _catalogReadAt < ReadAgainAfter || now - _lastBackgroundStart < ReadAgainAfter) return;

        AppLog.Info("Catalog", $"catalog read {(int)(now - _catalogReadAt).TotalMinutes} min ago; reading it again in the background");
        _backgroundRead = RefreshInBackgroundAsync(CancellationToken.None);
    }

    // Forces a fresh live fetch of the catalog, driving IsLoading/LoadedCount/TotalCount for the loading overlay.
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        AppLog.Debug("Catalog", "RefreshAsync: start");
        IsLoading = true;
        LoadedCount = 0;
        TotalCount = 0;
        try
        {
            var progress = new Progress<(int Loaded, int? Total)>(p =>
            {
                LoadedCount = p.Loaded;
                TotalCount = p.Total ?? 0;
            });

            var mods = await _cacheService.FetchAllAsync(progress, ct);
            AppLog.Debug("Catalog", $"RefreshAsync: live fetch done, {mods.Count} mods");
            AllMods = mods;
            MarkRead();
            var readAt = _catalogReadAt = _fullReadAt = DateTimeOffset.UtcNow;
            _ = Task.Run(() => _store.Save(mods, readAt, readAt), CancellationToken.None);

            // Replace the memoized task so future EnsureLoadedAsync calls see this fresh fetch.
            _loadTask = Task.FromResult(mods);
        }
        finally
        {
            IsLoading = false;
            AppLog.Debug("Catalog", "RefreshAsync: end (IsLoading = false)");
        }
    }

    //
    // Swaps in fresh listings for a handful of mods, found by the update watcher, without a whole
    // catalog fetch. A listing that isn't in the catalog is left out rather than added: the catalog
    // is the set the full fetch keeps (above the SPT floor), and the watcher only asks about mods
    // that are installed, so a missing one is one the catalog chose not to hold.
    //
    // Only a listing whose releases changed is swapped in. Some of what the watcher re-reads is
    // unchanged on every check (hand installs The Forge couldn't place), and rewriting a couple of
    // megabytes of cache for those each time would be for nothing.
    //
    // Returns whether anything was replaced. The memoized task is replaced as well, so a page
    // awaiting EnsureLoadedAsync afterwards sees the patched list.
    //
    public bool Patch(IReadOnlyList<Mod> fresh)
    {
        if (fresh.Count == 0 || AllMods.Count == 0) return false;

        var byId = fresh.GroupBy(m => m.Id).ToDictionary(g => g.Key, g => g.Last());
        var replaced = 0;

        var patched = AllMods
            .Select(m =>
            {
                if (!byId.TryGetValue(m.Id, out var listing) || ReleasesOf(listing) == ReleasesOf(m)) return m;
                replaced++;
                return listing;
            })
            .ToList();

        if (replaced == 0) return false;

        AllMods = patched;
        _loadTask = Task.FromResult(patched);
        var (readAt, fullAt) = (_catalogReadAt, _fullReadAt);
        _ = Task.Run(() => _store.Save(patched, readAt, fullAt));

        AppLog.Debug("Catalog", $"Patch: replaced {replaced} of {fresh.Count} fetched listings");
        return true;
    }

    //
    // OPEN-12 A4: listings the catalog doesn't have yet - a followed author's new mods, found by the
    // update watcher - added so their author page and Browse show them before the next full refresh.
    // Returns whether any were added.
    //
    public bool AddNew(IReadOnlyList<Mod> fresh)
    {
        if (fresh.Count == 0 || AllMods.Count == 0) return false;

        var known = AllMods.Select(m => m.Id).ToHashSet();
        var added = fresh.Where(m => known.Add(m.Id)).ToList();
        if (added.Count == 0) return false;

        var grown = AllMods.Concat(added).ToList();
        AllMods = grown;
        _loadTask = Task.FromResult(grown);
        var (readAt, fullAt) = (_catalogReadAt, _fullReadAt);
        _ = Task.Run(() => _store.Save(grown, readAt, fullAt));

        AppLog.Debug("Catalog", $"AddNew: added {added.Count} new listings");
        return true;
    }

    private static string ReleasesOf(Mod mod) =>
        string.Join(',', (mod.Versions ?? []).Select(v => $"{v.Id}:{v.Version}:{v.SptVersionConstraint}"));

    private async Task<List<Mod>> LoadAsync(CancellationToken ct)
    {
        AppLog.Debug("Catalog", "LoadAsync: start");

        // Off the UI thread: the cache file is a couple of megabytes of JSON for ~3000 mods, and
        // deserializing it inline was a visible stall on every launch with a warm cache.
        var cached = await Task.Run(_store.Load, ct);
        if (cached is not null)
        {
            // Use the disk cache immediately, then refresh in the background.
            AppLog.Debug("Catalog", $"LoadAsync: disk cache hit, {cached.Mods.Count} mods");
            AllMods = cached.Mods;
            SetLastRead(cached.FetchedAt);
            _catalogReadAt = cached.FetchedAt;
            _fullReadAt = cached.FullReadAt ?? cached.FetchedAt;
            _backgroundRead = RefreshInBackgroundAsync(ct);
            return cached.Mods;
        }

        AppLog.Debug("Catalog", "LoadAsync: disk cache miss, starting live fetch");
        IsLoading = true;
        LoadedCount = 0;
        TotalCount = 0;
        try
        {
            var progress = new Progress<(int Loaded, int? Total)>(p =>
            {
                AppLog.Debug("Catalog", $"LoadAsync: progress {p.Loaded}/{p.Total}");
                LoadedCount = p.Loaded;
                TotalCount = p.Total ?? 0;
            });

            // Stays on the UI thread since IsLoading below is a WPF-bound property.
            var mods = await _cacheService.FetchAllAsync(progress, ct);
            AppLog.Debug("Catalog", $"LoadAsync: live fetch done, {mods.Count} mods");
            AllMods = mods;
            MarkRead();
            var readAt = _catalogReadAt = _fullReadAt = DateTimeOffset.UtcNow;

            // Save off the UI thread.
            _ = Task.Run(() => _store.Save(mods, readAt, readAt), CancellationToken.None);

            return mods;
        }
        finally
        {
            IsLoading = false;
            AppLog.Debug("Catalog", "LoadAsync: end (IsLoading = false)");
        }
    }

    private async Task RefreshInBackgroundAsync(CancellationToken ct)
    {
        _lastBackgroundStart = DateTimeOffset.UtcNow;

        try
        {
            if (AllMods.Count > 0 && DateTimeOffset.UtcNow - _fullReadAt < FullReadEvery)
            {
                await ReadChangesAsync(ct).ConfigureAwait(false);
                return;
            }

            var fresh = await _cacheService.FetchAllAsync(null, ct).ConfigureAwait(false);
            var changed = !SameListings(AllMods, fresh);
            AllMods = fresh;
            MarkRead();
            _loadTask = Task.FromResult(fresh);
            _catalogReadAt = _fullReadAt = DateTimeOffset.UtcNow;
            _store.Save(fresh, _catalogReadAt, _fullReadAt);

            AppLog.Info("Catalog", $"background refresh: {fresh.Count} mods, {(changed ? "changed since the disk cache" : "unchanged")}");
            if (changed) RaiseCatalogChanged();
        }
        catch (OperationCanceledException)
        {
            // Cancelled or shutting down.
        }
        catch (SpModApiException ex)
        {
            AppLog.Warn("Catalog", $"background refresh failed, keeping the disk cache: {ex.Message}");
        }
        catch (HttpRequestException ex)
        {
            AppLog.Warn("Catalog", $"background refresh failed, keeping the disk cache: {ex.Message}");
        }
    }

    //
    // OPEN-88 O8: between the daily full reads, only the listings updated since the last read are
    // fetched and merged in - replaced where the catalog has them, added where it doesn't, and taken
    // out where they no longer reach the SPT floor. Deleted listings and download counts catch up at
    // the next full read.
    //
    private async Task ReadChangesAsync(CancellationToken ct)
    {
        var since = _catalogReadAt;
        var readAt = DateTimeOffset.UtcNow;
        var fresh = await _cacheService.FetchChangedSinceAsync(since, ct).ConfigureAwait(false);

        var byId = fresh.GroupBy(m => m.Id).ToDictionary(g => g.Key, g => g.Last());
        int replaced = 0, dropped = 0, releases = 0;
        var merged = new List<Mod>(AllMods.Count + fresh.Count);

        foreach (var mod in AllMods)
        {
            if (!byId.Remove(mod.Id, out var listing))
            {
                merged.Add(mod);
                continue;
            }

            if (!ModCacheService.StillRunsOnASupportedRelease(listing))
            {
                dropped++;
                continue;
            }

            if (ReleasesOf(listing) != ReleasesOf(mod)) releases++;
            replaced++;
            merged.Add(listing);
        }

        var added = byId.Values.Where(ModCacheService.StillRunsOnASupportedRelease).ToList();
        merged.AddRange(added);

        AllMods = merged;
        MarkRead();
        _loadTask = Task.FromResult(merged);
        _catalogReadAt = readAt;
        _store.Save(merged, readAt, _fullReadAt);

        AppLog.Info("Catalog", $"background refresh, changes only: {fresh.Count} listing(s) read, {replaced} replaced ({releases} with new releases), {added.Count} added, {dropped} dropped below SPT {SptReleases.Floor}");
        if (releases + added.Count + dropped > 0) RaiseCatalogChanged();
    }

    private static bool SameListings(IReadOnlyList<Mod> current, IReadOnlyList<Mod> fresh) =>
        current.Count == fresh.Count
        && current.Zip(fresh).All(p => p.First.Id == p.Second.Id && ReleasesOf(p.First) == ReleasesOf(p.Second));

    private void RaiseCatalogChanged()
    {
        if (CatalogChanged is null) return;

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) CatalogChanged.Invoke(this, EventArgs.Empty);
        else dispatcher.BeginInvoke(() => CatalogChanged?.Invoke(this, EventArgs.Empty));
    }

    // Raised on the UI thread when a background read replaces the catalog with a different one.
    public event EventHandler? CatalogChanged;
}
