using System.Net.Http;
using System.Windows;
using TCFModManager.App.Localization;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using TCFModManager.Core.SpModApi;

namespace TCFModManager.App.ViewModels;

// 
// Shared, app-lifetime cache of every addon published on sp-mod.com, backed by AddonCacheStore on
// disk with a background refresh. There are under a hundred addons in total against thousands of
// mods, so the whole set is held in memory and every lookup below is served from it - no addon
// screen ever waits on the network.
// 
public partial class AddonCacheViewModel : LocalizedViewModel
{
    private readonly AddonCacheService _cacheService = new(AppServices.SpModApi);
    private readonly AddonCacheStore _store = new();
    private Task? _loadTask;
    private Task? _backgroundRead;
    private bool _refreshing;

    private readonly Lock _merging = new();
    private readonly Lock _saving = new();

    // When sp-mod was last asked for the addons, or for those that changed.
    private DateTimeOffset? _readAt;

    private DateTimeOffset? _fullReadAt;

    // How long only the changed addons are asked for before all of them are read again (OPEN-102 Q5).
    private static readonly TimeSpan FullReadEvery = TimeSpan.FromDays(1);

    // Addon ids grouped by the mod they attach to, rebuilt whenever AllAddons is replaced.
    private IReadOnlyDictionary<int, List<Addon>> _byParent = new Dictionary<int, List<Addon>>();

    public IReadOnlyList<Addon> AllAddons { get; private set; } = [];

    public bool IsLoaded => _loadTask?.IsCompletedSuccessfully == true;

    // Any read running now, the ones with nothing on screen included.
    public bool IsReading => _refreshing || _loadTask is { IsCompleted: false } || _backgroundRead is { IsCompleted: false };

    public DateTimeOffset? ReadAt => _readAt;

    // Loads the addon catalog (from disk if cached, otherwise a live fetch) on first call; later calls await the same task.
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
        return ct.CanBeCanceled ? _loadTask.WaitAsync(ct) : _loadTask;
    }

    // 
    // The addons attached to a mod, most downloaded first. An addon whose parent isn't in the mod
    // catalog is never returned simply because nothing asks for it - which is also how detached
    // addons and addons to mods below the SPT cache floor stay out of the UI without a filter of
    // their own.
    // 
    public IReadOnlyList<Addon> ForMod(int modId) =>
        _byParent.TryGetValue(modId, out var addons) ? addons : [];

    public int CountFor(int modId) => ForMod(modId).Count;

    public Addon? ById(int addonId) => AllAddons.FirstOrDefault(a => a.Id == addonId);

    // Asks sp-mod for the addons that changed since the last read (OPEN-102 Q11), or for all of them when it isn't known when that was.
    public async Task RefreshAsync(IProgress<TimeSpan>? waiting = null, CancellationToken ct = default)
    {
        var readAt = DateTimeOffset.UtcNow;
        _refreshing = true;
        try
        {
            if (AllAddons.Count > 0 && _readAt is { } since)
                Take(await _cacheService.FetchChangedSinceAsync(since, ct, waiting), readAt, (held, read) => CatalogMerge.Changes(held, read.Listings));
            else
                Take(await _cacheService.FetchAllAsync(null, ct, waiting), readAt, CatalogMerge.Whole, whole: true);
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void Take(
        CatalogRead<Addon> read, DateTimeOffset readAt, Func<IReadOnlyList<Addon>, CatalogRead<Addon>, CatalogMerge.Result<Addon>> merge, bool whole = false)
    {
        List<Addon> addons;
        lock (_merging)
        {
            addons = merge(AllAddons, read).Listings;
            Hold(addons);
            _loadTask = Task.CompletedTask;
            _readAt = readAt;
            if (whole) _fullReadAt = readAt;
        }

        RaiseAddonsChanged();
        Save();
    }

    // Off the UI thread, and always the addons as they are by then: two saves can run in either order.
    private void Save() => _ = Task.Run(() =>
    {
        lock (_saving)
        {
            IReadOnlyList<Addon> addons;
            DateTimeOffset? readAt, fullReadAt;
            lock (_merging) (addons, readAt, fullReadAt) = (AllAddons, _readAt, _fullReadAt);

            _store.Save(addons, readAt, fullReadAt);
        }
    });

    //
    // Swaps in fresh listings for the installed addons, found by the update watcher (D3). Same
    // rule as ModCacheViewModel.Patch: an addon the cache doesn't hold is not added.
    //
    // Every installed addon is re-read on every check, so a listing is only swapped in when its
    // releases changed. Otherwise each check would raise AddonsChanged and redraw Browse under
    // whoever is reading it, hourly, for nothing.
    //
    public bool Patch(IReadOnlyList<Addon> fresh)
    {
        if (fresh.Count == 0 || AllAddons.Count == 0) return false;

        lock (_merging)
        {
            var merged = CatalogMerge.Known(AllAddons, fresh);
            if (merged.Replaced == 0) return false;
            Hold(merged.Listings);
        }

        RaiseAddonsChanged();
        Save();
        return true;
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        var cached = await Task.Run(_store.Load, ct);
        if (cached is not null)
        {
            AppLog.Debug("Addons", $"disk cache hit, {cached.Addons.Count} addons");
            lock (_merging)
            {
                Hold(cached.Addons);
                _readAt = cached.ReadAt;
                _fullReadAt = cached.FullReadAt;
            }

            RaiseAddonsChanged();
            if (CatalogSchedule.IsDue(_readAt, DateTimeOffset.UtcNow)) _backgroundRead = RefreshInBackgroundAsync(ct);
            return;
        }

        AppLog.Debug("Addons", "disk cache miss, starting live fetch");
        var readAt = DateTimeOffset.UtcNow;
        Take(await _cacheService.FetchAllAsync(null, ct), readAt, CatalogMerge.Whole, whole: true);
    }

    // With the catalog, when that is read again.
    public void ReadAgain()
    {
        if (IsLoaded && !IsReading) _backgroundRead = RefreshInBackgroundAsync(CancellationToken.None);
    }

    private async Task RefreshInBackgroundAsync(CancellationToken ct)
    {
        try
        {
            var readAt = DateTimeOffset.UtcNow;
            var whole = AllAddons.Count == 0 || _readAt is null || _fullReadAt is not { } full || readAt - full >= FullReadEvery;
            var read = await SpModTraffic.AutomaticAsync(() => whole
                ? _cacheService.FetchAllAsync(null, ct)
                : _cacheService.FetchChangedSinceAsync(_readAt!.Value, ct)).ConfigureAwait(false);
            Take(read, readAt, whole ? CatalogMerge.Whole : (held, changed) => CatalogMerge.Changes(held, changed.Listings), whole);
            AppLog.Info("Addons", $"background refresh: {AllAddons.Count} addons");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is SpModApiException or HttpRequestException or OperationCanceledException)
        {
            AppLog.Warn("Addons", $"background refresh failed, keeping the disk cache: {ex.Message}");
        }
    }

    private void Hold(List<Addon> addons)
    {
        AllAddons = addons;
        _byParent = addons
            .Where(a => a.ModId is not null)
            .GroupBy(a => a.ModId!.Value)
            .ToDictionary(
                g => g.Key,
                g => g.OrderByDescending(a => a.Downloads ?? 0).ToList());
    }

    private void RaiseAddonsChanged()
    {
        if (AddonsChanged is null) return;

        // The background refresh raises this off the UI thread, and every subscriber redraws
        // something bound to it.
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) AddonsChanged.Invoke(this, EventArgs.Empty);
        else dispatcher.BeginInvoke(() => AddonsChanged?.Invoke(this, EventArgs.Empty));
    }

    // Raised after AllAddons is replaced, so Browse can refresh its cards' addon badges.
    public event EventHandler? AddonsChanged;
}
