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
    private Task? _loadTask;

    // How long the catalog goes on asking only for what's new before it is read whole again (OPEN-102 Q3).
    private static readonly TimeSpan FullReadEvery = TimeSpan.FromDays(7);

    // How far back past the last read it looks, for a listing sp-mod was slow to show.
    private static readonly TimeSpan Overlap = TimeSpan.FromMinutes(15);

    private readonly Lock _merging = new();
    private readonly Lock _saving = new();

    private DateTimeOffset _catalogReadAt;
    private DateTimeOffset _fullReadAt;

    // The moment, by sp-mod's clock, up to which the reads so far have left nothing out.
    private DateTimeOffset? _completeTo;

    private DateTimeOffset _lastBackgroundStart;
    private Task? _backgroundRead;
    private bool _refreshing;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private int _loadedCount;

    [ObservableProperty]
    private int _totalCount;

    // How long sp-mod asked a read to wait before its next page, until that page arrives.
    [ObservableProperty]
    private TimeSpan? _waitingFor;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LastReadLabel))]
    private DateTimeOffset? _lastReadAt;

    public string? LastReadLabel => LastReadAt is { } at
        ? LocalizationService.Text(Strings.Installed_LastReadFormat, When(at.ToLocalTime()))
        : null;

    // The time alone for today, with the date for any other day.
    public static string When(DateTimeOffset at) =>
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

    // Any read running now, the ones with nothing on screen included.
    public bool IsReading => IsLoading || _refreshing || _backgroundRead is { IsCompleted: false };

    public DateTimeOffset? ReadAt => _catalogReadAt == default ? null : _catalogReadAt;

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
        if (!SpModTraffic.IsAutomatic) ReadAgainIfOld();
        return ct.CanBeCanceled ? _loadTask.WaitAsync(ct) : _loadTask;
    }

    private bool _isAway;

    // Whether the window is minimised or in the tray, where nothing reads the catalog again (OPEN-102 Q4).
    public void SetWindowAway(bool away)
    {
        if (_isAway == away) return;
        _isAway = away;
        ReadAgainIfOld();
    }

    private void ReadAgainIfOld()
    {
        if (_isAway || !IsLoaded || IsLoading || _backgroundRead is { IsCompleted: false }) return;

        var now = DateTimeOffset.UtcNow;
        if (!CatalogSchedule.IsDue(_catalogReadAt, now) || now - _lastBackgroundStart < CatalogSchedule.TryAgainAfter) return;

        AppLog.Info("Catalog", $"catalog read {(int)(now - _catalogReadAt).TotalMinutes} min ago; reading it again in the background");
        _backgroundRead = RefreshInBackgroundAsync(CancellationToken.None);
        AppServices.Addons.ReadAgain();
    }

    // How far back a read of what's new has to go.
    private DateTimeOffset ReadBackTo()
    {
        var since = _catalogReadAt.AddDays(-1);
        return _completeTo - Overlap is { } known && known > since ? known : since;
    }

    //
    // Asks sp-mod for what changed since the last read (OPEN-102 Q11), or for everything when there is
    // no catalog yet or it was last read whole a week ago. Returns whether it brought anything new,
    // and the newest update in sp-mod's answer. The caller tells the pages, with RaiseCatalogChanged.
    //
    public async Task<(bool Changed, DateTimeOffset? Newest)> RefreshAsync(IProgress<TimeSpan>? waiting = null, CancellationToken ct = default)
    {
        var readAt = DateTimeOffset.UtcNow;
        if (AllMods.Count == 0 || readAt - _fullReadAt >= FullReadEvery) return await ReadAllAsync(ct);

        _refreshing = true;
        try
        {
            var read = await _cacheService.FetchNewestAsync(ReadBackTo(), ct, waiting);
            var merged = Take(read, (held, news) => CatalogMerge.Changes(held, news.Listings), readAt);
            return (merged.Changed, read.Newest);
        }
        finally
        {
            _refreshing = false;
        }
    }

    // Reads the whole catalog, driving IsLoading/LoadedCount/TotalCount for the loading overlay.
    private async Task<(bool Changed, DateTimeOffset? Newest)> ReadAllAsync(CancellationToken ct)
    {
        AppLog.Debug("Catalog", "ReadAllAsync: start");
        IsLoading = true;
        LoadedCount = 0;
        TotalCount = 0;
        try
        {
            var read = await _cacheService.FetchAllAsync(ShowProgress(), ct, ShowWait());
            var merged = Take(read, CatalogMerge.Whole, DateTimeOffset.UtcNow, whole: true);
            return (merged.Changed, read.Newest);
        }
        finally
        {
            WaitingFor = null;
            IsLoading = false;
            AppLog.Debug("Catalog", "ReadAllAsync: end (IsLoading = false)");
        }
    }

    //
    // Merges a read into the catalog and saves it. The background reads and Refresh can finish in
    // either order, so each merges into the catalog as it is by then.
    //
    private CatalogMerge.Result<Mod> Take(
        CatalogRead<Mod> read,
        Func<IReadOnlyList<Mod>, CatalogRead<Mod>, CatalogMerge.Result<Mod>> merge,
        DateTimeOffset readAt,
        bool whole = false)
    {
        CatalogMerge.Result<Mod> merged;
        lock (_merging)
        {
            merged = merge(AllMods, read);
            AllMods = merged.Listings;
            _loadTask = Task.CompletedTask;
            _catalogReadAt = readAt;
            if (whole) _fullReadAt = readAt;
            if (read.CompleteTo is { } to && (_completeTo is null || to > _completeTo)) _completeTo = to;
        }

        MarkRead();
        Save();

        AppLog.Info("Catalog",
            $"merged into {merged.Listings.Count} mods: {merged.Replaced} replaced ({merged.Released} with new releases), {merged.Added} added, "
            + $"{merged.Dropped} dropped, {merged.Older} left as sp-mod's copy was older");
        return merged;
    }

    // Off the UI thread, and always the catalog as it is by then: two saves can run in either order.
    private void Save() => _ = Task.Run(() =>
    {
        lock (_saving)
        {
            IReadOnlyList<Mod> mods;
            DateTimeOffset readAt, fullAt;
            DateTimeOffset? completeTo;
            lock (_merging) (mods, readAt, fullAt, completeTo) = (AllMods, _catalogReadAt, _fullReadAt, _completeTo);

            _store.Save(mods, readAt, fullAt, completeTo);
        }
    });

    private Progress<(int Loaded, int? Total)> ShowProgress() => new(p =>
    {
        AppLog.Debug("Catalog", $"read {p.Loaded}/{p.Total}");
        WaitingFor = null;
        LoadedCount = p.Loaded;
        TotalCount = p.Total ?? 0;
    });

    private Progress<TimeSpan> ShowWait() => new(wait => WaitingFor = wait);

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

        CatalogMerge.Result<Mod> merged;
        lock (_merging)
        {
            merged = CatalogMerge.Known(AllMods, fresh);
            if (merged.Replaced == 0) return false;

            AllMods = merged.Listings;
            _loadTask = Task.CompletedTask;
        }

        Save();
        AppLog.Debug("Catalog", $"Patch: replaced {merged.Replaced} of {fresh.Count} fetched listings");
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

        List<Mod> added;
        lock (_merging)
        {
            var known = AllMods.Select(m => m.Id).ToHashSet();
            added = fresh.Where(m => known.Add(m.Id)).ToList();
            if (added.Count == 0) return false;

            var grown = AllMods.Concat(added).ToList();
            AllMods = grown;
            _loadTask = Task.CompletedTask;
        }

        Save();
        AppLog.Debug("Catalog", $"AddNew: added {added.Count} new listings");
        return true;
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        AppLog.Debug("Catalog", "LoadAsync: start");

        // Off the UI thread: the cache file is a couple of megabytes of JSON for ~3000 mods, and
        // deserializing it inline was a visible stall on every launch with a warm cache.
        var cached = await Task.Run(_store.Load, ct);
        if (cached is not null)
        {
            // Use the disk cache immediately, then refresh in the background when it is old enough.
            AppLog.Debug("Catalog", $"LoadAsync: disk cache hit, {cached.Mods.Count} mods");
            AllMods = cached.Mods;
            SetLastRead(cached.FetchedAt);
            _catalogReadAt = cached.FetchedAt;
            _fullReadAt = cached.FullReadAt ?? cached.FetchedAt;
            _completeTo = cached.CompleteTo;
            if (CatalogSchedule.IsDue(cached.FetchedAt, DateTimeOffset.UtcNow)) _backgroundRead = RefreshInBackgroundAsync(ct);
            return;
        }

        AppLog.Debug("Catalog", "LoadAsync: disk cache miss, starting live fetch");
        await ReadAllAsync(ct);
    }

    private async Task RefreshInBackgroundAsync(CancellationToken ct)
    {
        var readAt = _lastBackgroundStart = DateTimeOffset.UtcNow;

        try
        {
            CatalogMerge.Result<Mod> merged;
            if (AllMods.Count > 0 && readAt - _fullReadAt < FullReadEvery)
            {
                //
                // OPEN-88 O8: between the weekly full reads, only the listings updated since the last
                // read are fetched and merged in. Deleted listings and download counts catch up at the
                // next full read.
                //
                var changes = await SpModTraffic.AutomaticAsync(() => _cacheService.FetchNewestAsync(ReadBackTo(), ct)).ConfigureAwait(false);
                merged = Take(changes, (held, read) => CatalogMerge.Changes(held, read.Listings), readAt);
            }
            else
            {
                var all = await SpModTraffic.AutomaticAsync(() => _cacheService.FetchAllAsync(null, ct)).ConfigureAwait(false);
                merged = Take(all, CatalogMerge.Whole, DateTimeOffset.UtcNow, whole: true);
            }

            if (merged.Changed) RaiseCatalogChanged();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is SpModApiException or HttpRequestException or OperationCanceledException)
        {
            AppLog.Warn("Catalog", $"background refresh failed, keeping the disk cache: {ex.Message}");
        }
    }

    public void RaiseCatalogChanged()
    {
        if (CatalogChanged is null) return;

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) CatalogChanged.Invoke(this, EventArgs.Empty);
        else dispatcher.BeginInvoke(() => CatalogChanged?.Invoke(this, EventArgs.Empty));
    }

    // Raised on the UI thread when a read brings something new.
    public event EventHandler? CatalogChanged;
}
