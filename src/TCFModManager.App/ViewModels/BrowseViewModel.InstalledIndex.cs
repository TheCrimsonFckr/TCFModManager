using TCFModManager.App.Services;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;

namespace TCFModManager.App.ViewModels;

public partial class BrowseViewModel
{
    // Which RefreshInstalledIndexAsync is the newest - see there.
    private int _installedIndexGeneration;

    /// <summary>Scans the configured SPT install folder and matches it against the cached catalog to drive the
    /// install/update status dot on Browse's cards. Best-effort: no install path or nothing found just means
    /// no dot shows, not an error.</summary>
    // The filter runs again over the refreshed index, in the same place.
    private async Task RefreshAfterUpdateCheckAsync()
    {
        await RefreshInstalledIndexAsync();
        RefreshResults();
    }

    private async Task RefreshInstalledIndexAsync()
    {
        //
        // Every install in a run fires one of these, and each scans off the UI thread, so they can
        // finish out of order. Only the newest one started is kept: an older scan landing last
        // would put back marks from before the latest install.
        //
        var generation = ++_installedIndexGeneration;

        var installPath = AppServices.SptEnvironment.InstallPath;
        if (string.IsNullOrWhiteSpace(installPath))
        {
            _installedByGuid = new(StringComparer.OrdinalIgnoreCase);
            _installedByName = new(StringComparer.OrdinalIgnoreCase);
            if (IsStartingUp) AppServices.Startup.InstalledSkipped();
            return;
        }

        var timer = new StepTimer();
        var catalog = AppServices.ModCache.AllMods;
        var addons = AppServices.Addons.AllAddons;
        var sptVersion = AppServices.SptEnvironment.InstalledVersion;
        var records = AppServices.InstallManifest.Snapshot().Mods;
        timer.Lap("records");

        // Scan and match together off the UI thread. The match is the slow half - InstalledViewModel
        // has run it this way since the matching rewrite, and doing it inline here was the last
        // thing left holding the window blank while Browse loaded.
        var matched = await Task.Run(() =>
        {
            var scanned = InstalledScan.Run(installPath, catalog, records);
            timer.Lap("scan");

            // The manifest is passed even though Browse ignores IsAppManaged: it's what lets an
            // app-installed mod resolve to its exact catalog listing rather than a folder-name guess.
            var built = InstalledModCardViewModel.BuildFrom(scanned, catalog, sptVersion, records, addons)
                // Browse's cards are mods, so addon cards are left out of both indexes below - an
                // addon sharing a mod's name would otherwise mark that mod as installed.
                .Where(m => !m.IsAddon)
                .ToList();
            timer.Lap("match");
            return built;
        });

        if (generation != _installedIndexGeneration) return;

        if (IsStartingUp) AppServices.Startup.InstalledFound(matched.Count, matched.Count(m => m.UpdateAvailable == true && !m.IsDisabled));

        // Keyed by Guid when available, MatchedModName as a fallback. Only matched entries are indexed.
        _installedByGuid = matched
            .Where(m => !string.IsNullOrWhiteSpace(m.Guid))
            .GroupBy(m => m.Guid!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        _installedByName = matched
            .Where(m => !string.IsNullOrWhiteSpace(m.MatchedModName))
            .GroupBy(m => m.MatchedModName!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        timer.Lap("index");
        AppLog.Debug("Browse", $"installed index: {timer}");
    }

    private bool _installChangePending;

    private bool _installChangeRunning;

    private static readonly TimeSpan InstallChangeQuiet = TimeSpan.FromMilliseconds(750);

    // One index refresh once installs stop landing, rather than one per mod of a list apply.
    private async Task RefreshAfterInstallChangeAsync()
    {
        _installChangePending = true;
        if (_installChangeRunning) return;

        _installChangeRunning = true;
        try
        {
            while (_installChangePending)
            {
                _installChangePending = false;
                await Task.Delay(InstallChangeQuiet);
                if (_installChangePending) continue;

                await RefreshInstalledIndexAsync();
                ShowInstalledChange();
            }
        }
        finally
        {
            _installChangeRunning = false;
        }
    }

    //
    // After the installed index changes. Only the cards whose install changed are built again; every
    // other card on the page keeps its object and its container (OPEN-88 O2). With Hide installed
    // ticked the result set itself has changed - a mod just installed has to leave it - so the
    // filter runs again and the cards after it move up.
    //
    private void ShowInstalledChange()
    {
        if (IsOn(ModAttributeFilter.HideInstalled) && HasLoadedResults) RefreshResults();
        else KeepingCards(() => GoToPage(CurrentPage));
    }

    // The filter again over data that changed under the page: the same page, or for Endless the same
    // number of cards.
    private void RefreshResults()
    {
        if (HasLoadedResults) KeepingCards(() => ApplyFilter(keepPlace: true));
    }

    // Runs a page build that keeps each card on screen whose state is the same as when it was built.
    private void KeepingCards(Action build)
    {
        _reusePool = new Dictionary<ListingKey, (BrowseCardViewModel Card, string State)>(_shownCards);
        try
        {
            build();
        }
        finally
        {
            _reusePool = null;
        }
    }

    // What an addon's card, or a mod's, is built from besides the listing itself.
    private static string AddonCardState(InstalledModRecord? record, InstalledModCardViewModel? parentInstalled) =>
        string.Join('|', record?.Version ?? "-", InstallState(parentInstalled));

    private string ModCardState(Mod mod, InstalledModCardViewModel? installed, string? sptVersion) => string.Join('|',
        InstallState(installed),
        sptVersion,
        AppServices.SptCatalog.Releases.Count,
        AppServices.OlderVersions.VersionsOf(mod).Count,
        AppServices.Addons.CountFor(mod.Id),
        string.Join(',', _addonMatchesByMod.GetValueOrDefault(mod.Id, []).Select(a => a.Id)));

    private static string InstallState(InstalledModCardViewModel? installed) =>
        installed is null ? "-" : $"{installed.ModId}|{installed.InstalledVersion}|{installed.IsDisabled}|{installed.IsAppManaged}|{installed.UpdateAvailable}";

    // Re-reads the pins for the cards on screen, for a pin made on another page since.
    public void RefreshPins()
    {
        var pins = AppServices.ModLists.GetPins();
        foreach (var card in Results) card.RefreshPin(pins);
    }

    // Ticks "By authors you follow" (the notification's Open); the tick box re-filters as usual.
    private void ShowFollowed()
    {
        foreach (var option in AttributeOptions)
            if (option.Value == ModAttributeFilter.ByFollowedAuthors) option.IsSelected = true;
    }

    // Ticks "Mods you follow" (the followed-mods notification's Open, OPEN-87 D-Q8).
    private void ShowFollowedMods()
    {
        foreach (var option in AttributeOptions)
            if (option.Value == ModAttributeFilter.FollowedMods) option.IsSelected = true;
    }

    private static HashSet<int> FollowedModIds()
    {
        var ids = AppServices.FollowedMods.All.Where(f => !f.IsAddon).Select(f => f.Id).ToHashSet();
        ids.UnionWith(AppServices.FollowedMods.ModsWithFollowedAddons());
        return ids;
    }

    // Whether this listing is installed, as far as the last scan Browse made knows (OPEN-12 A4).
    public bool IsInstalled(Mod mod) => FindInstalledMatch(mod) is not null;

    private InstalledModCardViewModel? FindInstalledMatch(Mod mod)
    {
        if (!string.IsNullOrWhiteSpace(mod.Guid) && _installedByGuid.TryGetValue(mod.Guid, out var byGuid))
            return byGuid;

        if (!string.IsNullOrWhiteSpace(mod.Name) && _installedByName.TryGetValue(mod.Name, out var byName))
            return byName;

        return null;
    }
}
