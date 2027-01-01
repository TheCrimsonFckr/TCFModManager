using TCFModManager.App.Services;
using TCFModManager.App.ViewModels;
using TCFModManager.Core.Models;
using TCFModManager.Core.ServerMap;
using TCFModManager.Core.SpModApi;
using TCFModManager.Core.Services;

namespace TCFModManager.App;

// 
// Shared, app-lifetime instances of the Core services.
// 
internal static class AppServices
{
    public static SpModApiClient SpModApi { get; } = new(traffic: new SpModTraffic(usage: SpModUsageViewModel.OnThisPc()));

    // The requests to sp-mod today, and the limits on them (OPEN-102 S5).
    public static SpModUsageViewModel SpModUsage { get; } = new();

    // The SPT release list sp-mod.com publishes, used to resolve mod version constraints
    // to releases that actually shipped rather than the boundaries constraints are written with.
    public static SptReleaseCatalog SptCatalog { get; } = new(SpModApi, () => SptEnvironment.InstalledVersion);

    public static HeadlessAdviceService HeadlessAdvice { get; } = new(SpModApi);

    // The requests to sp-mod's website in the last minute (OPEN-107 Q15). Declared before Downloads, which keeps to it.
    public static SpModWebPace SpModPages { get; } = new();

    // With the user's sp-mod sign-in while there is one (OPEN-76 N2) - see SpModDownloadCookies.
    public static ModDownloadService Downloads { get; } = new(SpModDownloadCookies.CreateClient()) { WebPace = SpModPages };

    public static ModInstallManifestService InstallManifest { get; } = new();

    // Backs the Mod Groups window - which installed mods the user has sorted into which
    // self-defined group. Purely organizational; nothing else in the app reads it.
    public static ModGroupStore ModGroups { get; } = new();

    // The user's notes on installed mods (OPEN-52 N3).
    public static ModNoteStore ModNotes { get; } = new();

    public static ModLinkStore ModLinks { get; } = new();

    // The updates sp-mod holds back because they would break another installed mod (OPEN-12 F11).
    // Declared before anything that builds Installed cards, which read it.
    public static HeldBackUpdates HeldBack { get; } = new();

    // "Not for this SPT" warnings the user dismissed (OPEN-13 follow-up).
    public static DismissedSptWarningStore DismissedSptWarnings { get; } = new();

    public static EndorsedModStore EndorsedMods { get; } = new();

    // The authors the user follows (OPEN-12 A4). Before Browse, which reads it as it is built.
    public static FollowedAuthors Followed { get; } = new();

    // The mods and addons the user follows (OPEN-87 Part D).
    public static FollowedMods FollowedMods { get; } = new();

    // The sp-mod listings the user ignored (OPEN-30). Before Browse, which reads it as it is built.
    public static IgnoredMods Ignored { get; } = new();

    // Updates the user skipped (OPEN-52 N1). Before anything that builds Installed cards.
    public static SkippedUpdateStore SkippedUpdates { get; } = new();

    // OPEN-64: how long to wait before offering an update. Before anything that builds Installed cards.
    public static UpdateWaitStore UpdateWait { get; } = new();

    public static CardLayoutStore CardLayouts { get; } = new();

    // Copies of the SPT profiles, taken before the app changes the install (OPEN-12 F4).
    public static ProfileBackups ProfileBackups { get; } = new();

    // Places (and removes) a mod's files in the SPT install.
    public static UninstalledModStore UninstalledMods { get; } = new();

    public static KeepUpInstalls KeepUpInstalls { get; } = new();

    public static ListConfigStore ListConfigs { get; } = new();

    public static ModInstallService ModInstall { get; } = new(Downloads, InstallManifest, profileBackups: ProfileBackups, uninstalledMods: UninstalledMods);

    // Monitor mode's saved archives and what each would place - Data\downloads.json.
    public static DownloadLedgerService DownloadLedger { get; } = new();

    // Saves a mod's archive for the user to install by hand, instead of installing it.
    public static ModArchiveService ModArchive { get; } = new(Downloads, DownloadLedger);

    // OPEN-87 Part A: stop the server, install, start it again. Before the queue, which reads it.
    public static ServerUpdateRun ServerRun { get; } = new();

    // App-lifetime download queue. Declared before Browse because BrowseViewModel's
    // constructor subscribes to DownloadQueue.ItemInstalled and needs it already constructed.
    public static DownloadQueueViewModel DownloadQueue { get; } = new();

    //
    // Update notifications' timer. Declared before Browse for the same reason as DownloadQueue:
    // BrowseViewModel's constructor subscribes to UpdatesFound. It only needs SpModApi to be
    // built; everything else a check reads is looked up when the check runs.
    //
    public static UpdateWatcher UpdateWatcher { get; } = new();

    // Shared with MainWindow to render the mod details overlay at the window level.
    public static ModDetailsOverlayViewModel ModDetailsOverlay { get; } = new();

    // Shared with MainWindow to render the Installed page's per-mod update dialog at the window level.
    public static ModUpdateOverlayViewModel ModUpdateOverlay { get; } = new();

    public static AddonFitFollowUp AddonFollowUps { get; } = new();

    // Shared between Options and Browse for the detected SPT install/version.
    public static SptEnvironmentViewModel SptEnvironment { get; } = new();

    // The full sp-mod.com catalog, fetched once and reused across the app session.
    public static ModCacheViewModel ModCache { get; } = new();

    // The dependencies sp-mod lists for mods this app installed (OPEN-91).
    public static ListedDependencies ListedDependencies { get; } = new();

    public static OlderModVersions OlderVersions { get; } = new();

    // Every addon published on sp-mod.com, cached the same way the mod catalog is. Declared after
    // ModCache because an addon is only ever surfaced under a parent mod from that catalog.
    public static AddonCacheViewModel Addons { get; } = new();

    // Shared across every Browse page navigation, not re-created per visit.
    public static BrowseViewModel Browse { get; } = new();

    // Whether a newer release of this app has been published on sp-mod.com. Shared between the
    // banner in MainWindow, the nav item's badge and the App update page, so all three read one
    // check rather than each running their own.
    public static AppUpdateViewModel AppUpdate { get; } = new();

    // The startup screen's checklist (OPEN-87 Part C).
    public static StartupViewModel Startup { get; } = new();

    // Own mod lists following what the download queue installs (OPEN-87 Part B).
    public static ModListFollower ListFollower { get; } = new();

    // Whether the mod-page gate is switched off, and the wording the install buttons use to say so.
    // Shared so one setting change updates every button at once - see ModPageGateViewModel.
    public static ModPageGateViewModel ModPageGate { get; } = new();

    // Whether the Mod footprint page is switched on. Shared so the nav item and the Options switch
    // read one answer - see FootprintGateViewModel.
    public static FootprintGateViewModel FootprintGate { get; } = new();

    // Whether the Server page's cards are on the Profile page (OPEN-42) - see ServerPageGateViewModel.
    public static ServerPageGateViewModel ServerPageGate { get; } = new();

    // The Web pages page (OPEN-70) - see WebPagesViewModel.
    public static WebPagesViewModel WebPages { get; } = new();

    // Sidebar items switched off in Options (OPEN-72) - see NavItemsViewModel.
    public static NavItemsViewModel NavItems { get; } = new();

    // The crash bar at the top of the window (OPEN-54 N30) - see CrashWatcher.
    public static CrashBarViewModel CrashBar { get; } = new();

    // The bar for a damaged data file (OPEN-103 S6) - see DamagedFiles.
    public static DataFileBarViewModel DataFileBar { get; } = new();

    // Find the broken mod (OPEN-54 N27) - see BrokenModFinder.
    public static BrokenModFinder BrokenModFinder { get; } = new();

    // Back and Forward at the top of the sidebar (OPEN-56 N18) - see AppNavigation.
    public static NavigationHistoryViewModel History { get; } = new();

    // Signing in to sp-mod (OPEN-76) - see SpModAccountViewModel.
    public static SpModAccountViewModel SpModAccount { get; } = new();

    //
    // The Server Map connection: where the server is, whether it answered, and what it said.
    // Shared so the sidebar item, the Options section and the page read one connection rather than
    // each making their own - see ServerMapGateViewModel.
    //
    public static ServerMapGateViewModel ServerMap { get; } = new();

    private static ServerSharingViewModel? _sharing;

    public static ServerSharingViewModel Sharing => _sharing ??= new();

    //
    // Whether this install matches the server it is about to join. Shared rather than owned by the
    // Play page, because the answer is about the install and other places will want to ask it.
    //
    public static PreLaunchCheckViewModel PreLaunchCheck { get; } = new();

    private static PlayViewModel? _play;

    public static PlayViewModel Play => _play ??= new();

    // Every mod list this install holds, and which one it is currently following.
    public static ModListStore ModLists { get; } = PublishingPlaylists(new());

    private static ModListStore PublishingPlaylists(ModListStore store)
    {
        store.Saved += PublishProfilePlaylists;
        return store;
    }

    // For the players who connect: the Server Map mod reads which list each profile plays with.
    public static void PublishProfilePlaylists(ModListData data)
    {
        if (ServerMapProfileOwners.DirectoryFor(new SettingsService().Load().SptInstallPath) is { } directory)
            ServerMapProfilePlaylists.TryPublish(directory, ServerMapProfilePlaylists.From(data));
    }

    // Turns a mod list into an installed set and back - the scan and the downloads Core can't do
    // for itself. Declared after DownloadQueue, which it enqueues onto.
    public static ModListService ModListWorkflow { get; } = new();

    //
    // Tells the Server Map server this machine is here, once a minute while the app runs. Last,
    // because it subscribes to DownloadQueue and reads the install through ModListWorkflow.
    //
    public static ServerMapReporter ServerMapReporter { get; } = new();

    // OPEN-81: applies the served list on connect, when this install keeps up with the server.
    public static ServerAutoUpdater ServerAutoUpdate { get; } = new();

    public static HeadlessRestarter HeadlessRestart { get; } = new();
}
