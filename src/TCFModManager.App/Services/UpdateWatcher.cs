using System.Net.Http;
using TCFModManager.App.ViewModels;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using TCFModManager.Core.SpModApi;

namespace TCFModManager.App.Services;

//
// Update notifications' timer (D4, §5): every so often, ask sp-mod about what is installed,
// patch what it says moved into the catalog and addon caches, and announce any update that is news.
//
// The check never decides what counts as an update. It rebuilds the Installed page's own cards
// (BuildFrom) over the patched caches and takes the ones showing an arrow, so a notification can
// never name an update Installed doesn't show (D2). Which of those are news is UpdateAnnouncer's
// call, in Core, where it is tested.
//
// Runs whichever page is open. The loop lives on the UI thread's context so every cache swap and
// event happens there, the same as a page's own scan; the disk scan and the matching go to the
// thread pool, and the requests are asynchronous, so nothing here holds the window up.
//
internal sealed class UpdateWatcher
{
    private readonly SettingsService _settings = new();
    private readonly UpdateNotificationStore _store = new();
    private readonly UpdateCheckService _checker = new(AppServices.SpModApi);

    private CancellationTokenSource? _loop;
    private bool _checking;

    // The arrows the last check left showing, so the pages are only told when they changed.
    private HashSet<(int ModId, bool IsAddon, string Version)>? _lastShown;

    //
    // Raised on the UI thread after a check that changed which installed mods show an update, or
    // at which version. Installed rescans if it has been opened; Browse redraws its status dots.
    //
    public event EventHandler? UpdatesFound;

    public bool IsRunning => _loop is not null;

    //
    // Starts the timer if the feature is on, or restarts it on a new interval. The first check
    // runs one interval from now - never at launch (R2), so opening the app never raises a toast.
    // Must be called on the UI thread.
    //
    public void Start()
    {
        Stop();

        var settings = _settings.Load().UpdateNotifications;
        if (!settings.Enabled || WineHost.IsWine) return;

        var interval = settings.Interval.ToTimeSpan();
        _loop = new CancellationTokenSource();
        _ = RunAsync(interval, _loop.Token);

        AppLog.Info("Updates", $"checking every {interval:g}, first check at {DateTime.Now + interval:HH:mm}");
    }

    public void Stop()
    {
        if (_loop is null) return;

        _loop.Cancel();
        _loop.Dispose();
        _loop = null;

        AppLog.Info("Updates", "checks stopped");
    }

    //
    // Called when the feature is switched on: the next check records what's already available
    // without announcing it (D6), and the timer starts.
    //
    public void SwitchedOn()
    {
        _store.ResetBaseline();
        UpdateToasts.Listen();
        Start();
    }

    //
    // Runs a check straight away - the Options page's Check now, and the tray's "Check for updates
    // now" (§8a, step 5). Counts exactly like a timer tick: a baseline check announces nothing, and
    // what it announces isn't announced again. The timer keeps its own schedule.
    //
    public Task<UpdateCheckOutcome> CheckNowAsync() =>
        SpModTraffic.AskAnywayAsync(() => CheckAsync(_loop?.Token ?? CancellationToken.None));

    public static readonly TimeSpan RescanReadsAfter = TimeSpan.FromMinutes(1);

    public bool CatalogIsStale =>
        AppServices.ModCache.LastReadAt is not { } at || DateTimeOffset.UtcNow - at > RescanReadsAfter;

    public bool ShouldReadForRescan()
    {
        if (CatalogIsStale) return true;

        var seconds = (int)(DateTimeOffset.UtcNow - AppServices.ModCache.LastReadAt!.Value).TotalSeconds;
        AppLog.Info("Updates", $"rescan: sp-mod asked {seconds}s ago, not asking again");
        return false;
    }

    public async Task<bool> RefreshForRescanAsync(CancellationToken ct = default)
    {
        var lastRead = AppServices.ModCache.LastReadAt;
        if (!CatalogIsStale) return false;

        AppLog.Info("Updates", lastRead is null
            ? "rescan: catalog never read this session, asking sp-mod about installed mods"
            : $"rescan: sp-mod last asked {(int)(DateTimeOffset.UtcNow - lastRead.Value).TotalSeconds}s ago, asking about installed mods");
        var outcome = await SpModTraffic.AskAnywayAsync(() => CheckAsync(ct, announce: false));
        return outcome.Result == UpdateCheckResult.Checked;
    }

    //
    // The installed mods' half of Browse's Refresh, straight after the catalog and the addons were
    // read. catalogChanged: that brought something new, which the pages are told of here.
    //
    public Task<UpdateCheckOutcome> CheckAfterRefreshAsync(bool catalogChanged) =>
        CheckAsync(CancellationToken.None, announce: false, refreshed: catalogChanged);

    private async Task RunAsync(TimeSpan interval, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(interval);

        try
        {
            while (await timer.WaitForNextTickAsync(ct))
                await SpModTraffic.AutomaticAsync(() => CheckAsync(ct));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Switched off, or the interval changed and a new loop has started.
        }
    }

    private async Task<UpdateCheckOutcome> CheckAsync(CancellationToken ct, bool announce = true, bool? refreshed = null)
    {
        // A tick that lands while the previous check is still going is skipped, not queued (§5).
        if (_checking) return new UpdateCheckOutcome(UpdateCheckResult.AlreadyChecking);
        _checking = true;

        try
        {
            return await CheckCoreAsync(ct, announce, refreshed);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (SpModApiRateLimitedException ex)
        {
            // Nothing is retried within the tick; the next one tries again (§5).
            if (ex.Why == SpModHold.SwitchedOff) AppLog.Info("Updates", "check skipped: requests to sp-mod are switched off");
            else AppLog.Warn("Updates", $"check skipped: sp-mod is rate limiting ({ex.Message}), trying again next time");
            return new UpdateCheckOutcome(UpdateCheckResult.RateLimited, HeldUp: ex);
        }
        catch (Exception ex) when (ex is SpModApiException or HttpRequestException or TaskCanceledException)
        {
            // Offline, or sp-mod is down. Skipped, not caught up later.
            AppLog.Warn("Updates", $"check skipped: couldn't reach sp-mod ({ex.Message})");
            return new UpdateCheckOutcome(UpdateCheckResult.Offline);
        }
        catch (Exception ex)
        {
            // A check that fails for any other reason must not take the timer down with it.
            AppLog.Error("Updates", "check failed", ex);
            return new UpdateCheckOutcome(UpdateCheckResult.Failed);
        }
        finally
        {
            _checking = false;
        }
    }

    private async Task<UpdateCheckOutcome> CheckCoreAsync(CancellationToken ct, bool announce, bool? refreshed)
    {
        var installPath = AppServices.SptEnvironment.InstallPath;
        var sptVersion = AppServices.SptEnvironment.InstalledVersion;

        if (string.IsNullOrWhiteSpace(installPath) || string.IsNullOrWhiteSpace(sptVersion))
        {
            AppLog.Info("Updates", "check skipped: no SPT install set");
            return new UpdateCheckOutcome(UpdateCheckResult.NoInstall);
        }

        // An install or a list apply in progress would be scanned half-placed (§5).
        if (AppServices.DownloadQueue.Items.Any(i => !i.IsFinished))
        {
            AppLog.Info("Updates", "check skipped: the download queue is busy");
            return new UpdateCheckOutcome(UpdateCheckResult.QueueBusy);
        }

        await AppServices.ModCache.EnsureLoadedAsync(ct);
        await AppServices.Addons.EnsureLoadedAsync(ct);

        var records = AppServices.InstallManifest.Snapshot().Mods;

        var scanned = await Task.Run(() => InstalledScan.Run(installPath, AppServices.ModCache.AllMods, records), ct);
        var cards = await BuildCardsAsync(scanned, sptVersion, records, ct);

        // Only matched mods with a version can be asked about. Addons aren't covered by the
        // endpoint (D3) and are re-read below instead.
        var mods = cards
            .Where(c => !c.IsAddon && c.ModId is not null && !string.IsNullOrWhiteSpace(c.InstalledVersion))
            .Select(c => (c.ModId!.Value, c.InstalledVersion!))
            .DistinctBy(m => m.Item1)
            .ToList();

        var addonIds = cards
            .Where(c => c.IsAddon && c.ModId is not null)
            .Select(c => c.ModId!.Value)
            .Distinct()
            .ToList();

        // The mods with an update, and the ones sp-mod couldn't place - a hand install whose
        // version came from its files and matches no release (R7). Both are re-read in one go.
        var answer = mods.Count == 0 ? null : await _checker.FindUpdatedModsAsync(mods, sptVersion, ct);
        var refetch = answer?.ToRefetch ?? [];

        // An update that would break another installed mod is no update (OPEN-12 F11): set before the
        // cards are rebuilt below, so no toast announces one.
        var heldChanged = AppServices.HeldBack.Set(answer?.HeldBack ?? [], sptVersion, answer?.NotForSpt, answer?.UpToDate, answeredFor: mods);

        if (answer is not null) AppServices.ModCache.MarkRead();

        var patched = false;
        if (refetch.Count > 0) patched |= AppServices.ModCache.Patch(await _checker.FetchModsAsync(refetch, ct));
        if (addonIds.Count > 0 && refreshed is null) patched |= AppServices.Addons.Patch(await _checker.FetchAddonsAsync(addonIds, ct));

        if (!announce)
        {
            AppLog.Info("Updates", $"rescan check: {mods.Count} mods and {addonIds.Count} addons, {answer?.Updated.Count ?? 0} moved on sp-mod, {(patched ? "catalog patched" : "nothing new")}");
            if (patched || heldChanged || refreshed == true) UpdatesFound?.Invoke(this, EventArgs.Empty);
            return new UpdateCheckOutcome(UpdateCheckResult.Checked);
        }

        // Rebuilt over the same scan, so the only thing that differs is what the caches now say.
        if (patched || heldChanged) cards = await BuildCardsAsync(scanned, sptVersion, records, ct);

        // Exactly the cards Installed shows an arrow on: a disabled mod's arrow is hidden (§7).
        var available = cards
            .Where(c => c.UpdateAvailable == true && !c.IsDisabled && c.ModId is not null)
            .Select(c => new UpdateCandidate(
                c.ModId!.Value, c.IsAddon, c.DisplayTitle, c.UpdateVersion ?? c.LatestPublishedVersion ?? string.Empty))
            .ToList();

        var previous = _store.Load();
        var result = UpdateAnnouncer.Pick(available, previous, AppServices.DownloadLedger.Pending(), DateTimeOffset.Now);
        _store.Save(result.State);

        UpdateToasts.Show(result.New);

        // OPEN-12 A4 (R7): new mods from followed authors, announced the same way.
        var catalogGrew = await AnnounceFollowedAsync(ct);

        // OPEN-87 Part D: new releases of followed mods and addons that aren't installed.
        await AnnounceFollowedModsAsync(cards, sptVersion, ct);

        AppLog.Info("Updates",
            $"checked {mods.Count} mods and {addonIds.Count} addons: {answer?.Updated.Count ?? 0} moved on sp-mod, "
            + $"{answer?.NotRecognised.Count ?? 0} read directly, "
            + $"{available.Count} with an update, {result.New.Count} announced"
            + (previous.BaselineTaken ? string.Empty : " (baseline - nothing is announced on the first check)"));

        var shown = available.Select(c => (c.ModId, c.IsAddon, c.Version)).ToHashSet();
        // A patched cache always goes to the pages - a release that isn't an update still changes
        // a card's "Latest published" line - and so does a different set of arrows.
        var changed = patched || catalogGrew || (_lastShown is not null && !shown.SetEquals(_lastShown));
        _lastShown = shown;

        if (changed) UpdatesFound?.Invoke(this, EventArgs.Empty);

        return new UpdateCheckOutcome(UpdateCheckResult.Checked, available.Count, result.New.Count, !previous.BaselineTaken);
    }

    // How many of sp-mod's newest listings each check reads for followed authors' new mods - more
    // than are published between two checks at the shortest interval.
    private const int NewModsLookback = 50;

    //
    // OPEN-12 A4, R7: reads sp-mod's newest listings and announces the ones by followed authors
    // published since they were followed (NewModAnnouncer). A failure here is logged and leaves the
    // update half of the check standing. Returns whether the catalog gained listings.
    //
    private async Task<bool> AnnounceFollowedAsync(CancellationToken ct)
    {
        var followed = AppServices.Followed.All;
        if (followed.Count == 0) return false;

        try
        {
            var newest = await AppServices.SpModApi.GetModsAsync(
                new ModsQuery { Sort = "-published_at", PerPage = NewModsLookback, Include = "category,versions" }, ct);

            var state = _store.Load();
            var (fresh, announced) = NewModAnnouncer.Pick(newest.Data, followed, state.AnnouncedNewMods, AppServices.Ignored.Ids);
            state.AnnouncedNewMods = announced;
            _store.Save(state);

            UpdateToasts.ShowNewMods(fresh);
            AppLog.Info("Authors", $"read {newest.Data.Count} newest listings for {followed.Count} followed authors: {fresh.Count} announced");

            return AppServices.ModCache.AddNew(newest.Data);
        }
        catch (Exception ex) when (ex is SpModApiException or HttpRequestException)
        {
            AppLog.Warn("Authors", $"couldn't check followed authors for new mods: {ex.Message}");
            return false;
        }
    }

    //
    // OPEN-87 Part D (D-Q2 to D-Q9): reads the listings of the followed mods and addons that aren't
    // installed and announces each one's new release once (FollowedModAnnouncer). Installed ones are
    // left to the update notification, and one gone from sp-mod is marked and not read again. A failure
    // here is logged and leaves the rest of the check standing.
    //
    private async Task AnnounceFollowedModsAsync(IReadOnlyList<InstalledModCardViewModel> cards, string sptVersion, CancellationToken ct)
    {
        var followed = AppServices.FollowedMods.All;
        if (followed.Count == 0) return;

        var installed = cards.Where(c => c.ModId is not null).Select(c => (c.ModId!.Value, c.IsAddon)).ToHashSet();
        var toCheck = FollowedModAnnouncer.ToCheck(followed, installed).ToList();
        if (toCheck.Count == 0) return;

        try
        {
            var modIds = toCheck.Where(f => !f.IsAddon).Select(f => f.Id).ToList();
            var addonIds = toCheck.Where(f => f.IsAddon).Select(f => f.Id).ToList();
            IReadOnlyList<Mod> mods = modIds.Count == 0 ? [] : await _checker.FetchModsAsync(modIds, ct);
            IReadOnlyList<Addon> addons = addonIds.Count == 0 ? [] : await _checker.FetchAddonsAsync(addonIds, ct);

            var (news, now) = FollowedModAnnouncer.Pick(followed, installed, mods, addons, sptVersion);
            var gone = now.Count(f => f.Gone) - followed.Count(f => f.Gone);
            AppServices.FollowedMods.Replace(now);
            UpdateToasts.ShowFollowedMods(news);

            AppLog.Info("Following", $"read {toCheck.Count} followed mod(s) and addon(s) not installed: {news.Count} with a new release" +
                (news.Count == 0 ? "" : $" ({string.Join(", ", news.Select(n => $"{n.Name} {n.Version}"))})") +
                (gone > 0 ? $", {gone} no longer on sp-mod" : ""));
        }
        catch (Exception ex) when (ex is SpModApiException or HttpRequestException)
        {
            AppLog.Warn("Following", $"couldn't check followed mods for new releases: {ex.Message}");
        }
    }

    private static Task<List<InstalledModCardViewModel>> BuildCardsAsync(
        IReadOnlyList<InstalledMod> scanned, string sptVersion, IReadOnlyList<InstalledModRecord> records, CancellationToken ct)
    {
        // Read here, on the UI thread, so a cache swap landing mid-build can't change the list under it.
        var catalog = AppServices.ModCache.AllMods;
        var addons = AppServices.Addons.AllAddons;

        return Task.Run(() => InstalledModCardViewModel.BuildFrom(scanned, catalog, sptVersion, records, addons), ct);
    }
}

public enum UpdateCheckResult
{
    Checked,
    AlreadyChecking,
    NoInstall,
    QueueBusy,
    Offline,
    RateLimited,
    Failed,
}

// What one check came to. The counts are only meaningful when Result is Checked.
internal sealed record UpdateCheckOutcome(
    UpdateCheckResult Result, int Available = 0, int Announced = 0, bool WasBaseline = false, SpModApiRateLimitedException? HeldUp = null);
