using System.Text.Json.Serialization;
using TCFModManager.Core.ServerMap;

namespace TCFModManager.Core.Models;

// Persisted application settings.
public sealed class AppSettings
{
    public string? SptInstallPath { get; set; }

    // How long removed mods stay in the install's holding folder before they are deleted (R11, R15).
    public TCFModManager.Core.Services.RemovedModsRetention RemovedModsRetention { get; set; } =
        TCFModManager.Core.Services.RemovedModsRetention.FourteenDays;

    //
    // What this machine does with that install: whether anyone plays on it, and whether it runs a
    // Fika headless client. Together they decide which entries of a SERVED mod list are this
    // machine's to install - see InstallRole.ScopeFor.
    //
    // Two questions rather than one mode, because "dedicated headless" is just the second without
    // the first, and the machine that does both needs no value of its own.
    //
    // NULL MEANS NOT YET ANSWERED, which is why these are nullable and not plain bools. The app has
    // to tell "nobody has been asked" from "asked, and the answer was no" - the first is what makes
    // the setup prompt appear exactly once, and a plain false would make it either appear forever or
    // never. Absent from the file until answered, so an install that never meets the question keeps
    // a settings.json that says nothing about it.
    //
    // Nothing on disk can answer the first: a headless install has SPT.Server.exe like any other.
    // The headless launcher answers the second, and only the person setting the app up knows the
    // first, which is why it is asked at all rather than detected.
    //
    public bool? PlaysHere { get; set; }

    public bool? RunsHeadlessClient { get; set; }

    //
    // The Fika headless launcher, named outright, for a setup where it is not in the install folder.
    //
    // Detection looks at the top of the install folder and nowhere else, deliberately: the exe is
    // the whole signal that a machine is a headless, and every widening of that search so far has
    // either missed the real launcher or matched a player's one - see SptLaunchService. A path
    // somebody typed is not a guess, so it is the answer for any layout the search cannot reach,
    // including a manager sitting beside the SPT folder rather than inside it.
    //
    // Wins over detection when it points at a file that exists, and is ignored when it does not -
    // a moved or renamed exe falls back to the search rather than leaving the card dead.
    //
    public string? HeadlessLauncherPath { get; set; }

    //
    // Whether Start server on the Play page also opens the SPT launcher once the server is up -
    // up meaning listening on its port, which is when the launcher can reach it. Off by default:
    // a machine that hosts for others often has nobody playing on it.
    //
    public bool StartLauncherAfterServer { get; set; }

    //
    // Whether Start server (and its restart) runs the server with no console window. Its log is
    // still written to user/logs and shown on the Play page; Stop server asks it to stop with
    // Ctrl+C, as the window's close did. Off by default: the window is where SPT has always shown
    // what it is doing.
    //
    public bool HideServerWindow { get; set; }

    //
    // Whether the Server page's cards sit on the Profile page instead (OPEN-42). Only applies while
    // the server runs in its own window; the setting is kept while it doesn't.
    //
    public bool ShowServerOnProfile { get; set; }

    //
    // Close the game when this install's SPT server stops - by Stop server, from its own window, or
    // a crash (the App's GameCloser). Off unless ticked on the Play page.
    //
    public bool CloseGameWithServer { get; set; }

    //
    // OPEN-45: stop this install's SPT server once the game has been closed for
    // StopServerAfterGameSeconds (the App's ServerStopper). Off unless switched on, on the server card
    // or in Options.
    //
    public bool StopServerWithGame { get; set; }

    public int StopServerAfterGameSeconds { get; set; } = 60;

    // OPEN-45: stop the server after the wait even while this install's Fika headless runs, leaving
    // the headless as it is. Off: the wait starts once the headless is down too.
    public bool StopServerIgnoresHeadless { get; set; }

    // OPEN-52 N33: Start server also starts the Fika headless once the server is up, and Restart
    // server restarts it too.
    public bool StartHeadlessWithServer { get; set; }

    // Mod tools hidden from the Play page, by ModTool.Key (the .exe's install-relative path,
    // lowercased). See ModTools.
    public List<string> HiddenModTools { get; set; } = [];

    // OPEN-68 feature tours.
    public bool ShowFeatureTours { get; set; } = true;

    public List<string> SeenTours { get; set; } = [];

    // Whether Help has been opened before. Getting started is expanded on the first visit only.
    public bool HelpOpened { get; set; }

    // OPEN-75: hints while Find the mod runs.
    public bool SearchGuide { get; set; }

    public string? LastRunVersion { get; set; }

    // v2.0.0: BetaLeftovers.Tidy has run on this install.
    public bool BetaLeftoversTidied { get; set; }

    //
    // OPEN-12 F20, experimental: the Play page's Play card starts the game itself - server, profile,
    // the launcher's checks, patches and bundles - instead of opening SPT's launcher
    // (SptDirectLaunch). Off by default (R2); only used on SPT 4.1.3 and later in 4.1, and on 5.0.
    //
    public bool DirectLaunch { get; set; }

    // The profile Play starts (its profile id), picked on the Play page. Null: the one SPT's launcher
    // last started, else the first.
    public string? DirectLaunchProfileId { get; set; }

    // Play and the profile list use the Server Map server (ServerMap.Host) instead of this install's own.
    public bool PlayOnServerMapHost { get; set; }

    // The profile Play starts on the Server Map server (its profile id).
    public string? RemotePlayProfileId { get; set; }

    // OPEN-92 Q1/Q15: profiles (ids) Play no longer offers to link to a mod list, and whether it offers at all.
    public List<string> ProfileLinkDeclined { get; set; } = [];

    public bool ProfileLinkOfferOff { get; set; }

    // Minimise this app once the game has started from it, as SPT's launcher does by default.
    public bool MinimizeWhilePlaying { get; set; } = true;

    //
    // The two answers as the roles the rest of the app reasons about.
    //
    // An unanswered PlaysHere reads as yes. An install nobody has been asked about is overwhelmingly
    // somebody's own game, and the wrong guess in the other direction would filter a served list
    // down to the headless share on a machine with a player sitting at it.
    //
    [JsonIgnore]
    public InstallRoles Roles =>
        (PlaysHere is not false ? InstallRoles.Player : InstallRoles.None)
        | (RunsHeadlessClient is true ? InstallRoles.Headless : InstallRoles.None);

    // Whether the setup question has been put to anyone yet. Both halves, because a file written by
    // a build that only knew one of them is still a file that has not been answered.
    [JsonIgnore]
    public bool InstallRolesAnswered => PlaysHere is not null && RunsHeadlessClient is not null;

    // The app version whose update banner the user dismissed, so a release they've decided to skip
    // (a bug-fix one, most likely) stops raising the banner on every launch. It's compared as an
    // exact string, so anything published after it raises a fresh one.
    public string? DismissedAppUpdateVersion { get; set; }

    //
    // Which theme to use. Written as a name rather than a number, because settings.json is offered
    // for hand-editing on the Options page and "Theme": 2 would mean nothing to whoever opened it.
    //
    // Defaults to following Windows, so the app matches the rest of the desktop without anyone
    // having to find this setting - which is the point of supporting themes at all.
    //
    // This does mean an install upgrading from a build with no Theme key changes appearance on
    // first launch if Windows is set to light. That is deliberate rather than overlooked: the
    // alternative is a feature almost nobody discovers, and putting it back is one dropdown.
    //
    [JsonConverter(typeof(JsonStringEnumConverter<ThemePreference>))]
    public ThemePreference Theme { get; set; } = ThemePreference.FollowSystem;

    public string? ThemeId { get; set; }

    // OPEN-52 N24: animations on, off, or as Windows' Animation effects setting says.
    [JsonConverter(typeof(JsonStringEnumConverter<AnimationPreference>))]
    public AnimationPreference Animations { get; set; } = AnimationPreference.FollowWindows;

    public int UiScale { get; set; } = 100;

    public bool UiScaleMatchesWindows { get; set; }

    //
    // Which language the app's own text is read in, as a BCP-47 tag - "ru", "de", "pt-BR".
    //
    // NULL OR ABSENT MEANS FOLLOW WINDOWS, the same way Theme's default follows it: the app takes
    // the user's Windows display languages in their own order and uses the first one it has
    // resources for, and English when it has none of them. A tag is stored only once someone picks
    // a language on the Options page.
    //
    // A tag rather than an enum because languages are not a closed set - a translation arriving as
    // one more resource file should need no code. A tag with nothing behind it (a language dropped
    // from a later build, or a typo in a hand-edited file) is ignored and the default is used,
    // which is the rule this file already follows for a page default that no longer parses.
    //
    // Only the text follows this. Dates and numbers keep following the Windows regional setting,
    // which is a separate choice the user already made.
    //
    public string? Language { get; set; }

    //
    // Skips the "read the mod's page first" gate before anything is downloaded.
    //
    // Off by default, and turning it on is confirmed on the Options page, because the gate is not
    // busywork: a mod's page is where its author puts install steps, requirements, known conflicts
    // and warnings, and this app has no way to tell you which mods need reading before they will
    // work. Someone who knows their setup can reasonably turn it off; someone who doesn't should be
    // told what they are giving up first.
    //
    // Does not apply to this app's own update, which always asks - that page carries its release
    // notes.
    //
    public bool SkipModPageConfirmation { get; set; }

    //
    // Whether the Mod footprint page appears in the sidebar at all.
    //
    // OFF by default, deliberately. The page reads what each mod ships and describes how much of
    // the game it is positioned to touch - it times nothing and measures nothing, and what a mod
    // actually costs depends on hardware, settings and mod interactions it cannot see. Someone who
    // has read what it is can turn it on and take it for what it is; someone who meets a "Heavy"
    // label with no context is being handed a conclusion the app never made. Opt-in until the
    // measurement side of this exists to back it up.
    //
    public bool ShowModFootprintPage { get; set; }

    // OPEN-70: whether the Web pages page appears in the sidebar while the server runs.
    public bool ShowWebPagesPage { get; set; } = true;

    // OPEN-104: Debug lines in the log. The file named verbose turns them on too, whatever this says.
    public bool DebugMode { get; set; }

    // OPEN-72: sidebar items switched off in Options (NavItemsViewModel keys). Empty shows them all.
    public List<string> HiddenNavItems { get; set; } = [];

    //
    // Whether the Installed page tags each mod with the mod lists it belongs to. On by default -
    // the badges are the point of having lists visible at all - but an install with several lists
    // puts a row of chips on every card, so it can be turned off to quieten the page down.
    //
    public bool ShowModListBadges { get; set; } = true;

    public bool ModListsCompactRows { get; set; }

    // OPEN-87 Part B: own mod lists move to a newer version an install leaves, and the served one is served again.
    public bool ListsFollowUpdates { get; set; } = true;

    // OPEN-87 A-Q1: what an install waiting on this install's server does.
    [JsonConverter(typeof(JsonStringEnumConverter<ServerRunningOnUpdate>))]
    public ServerRunningOnUpdate WhenServerRunning { get; set; } = ServerRunningOnUpdate.Wait;

    // Whether Browse shows the addons a search matches in a bar above the results (OPEN-36).
    public bool ShowAddonMatches { get; set; } = true;

    //
    // Where the main window opens and how big. Always present, the same as ServerMap below, and
    // never null for the same reason: this file is offered for hand-editing, so a "Window": null
    // written into it is a thing that happens rather than a thing to assume away.
    //
    public WindowSettings Window
    {
        get => _window;
        set => _window = value ?? new WindowSettings();
    }

    //
    // What the Installed and Browse pages open filtered and sorted to, saved from those pages
    // rather than set here - see PageDefaults.
    //
    // Null means the page has never had a default saved and uses the app's own, which is why these
    // two are nullable when everything else on this class has a value. Clearing a saved default
    // sets it back to null rather than writing out an object full of nothing.
    //
    public InstalledPageDefaults? InstalledDefaults { get; set; }

    public BrowsePageDefaults? BrowseDefaults { get; set; }

    //
    // The Filters panel sections pinned to the row under the search bar on each page (OPEN-24), by
    // section name. A layout preference, not a filter: Clear filters, Restore my defaults and Save
    // as default leave it alone. Null or empty means nothing pinned; see PinnedFilters.Normalise.
    //
    public List<string>? InstalledPinnedFilters { get; set; }

    public List<string>? BrowsePinnedFilters { get; set; }

    // Named filter presets on each page (OPEN-25), in the order they were made. Separate from the
    // page defaults above: applying one changes the page now, never what it opens at.
    public List<BrowseFilterPreset> BrowseFilterPresets { get; set; } = [];

    public List<InstalledFilterPreset> InstalledFilterPresets { get; set; } = [];

    public List<CardLayout> CardLayouts { get; set; } = [];

    // The sp-mod authors the user follows (OPEN-12 A4) - a Browse and Installed filter, a list in Options, and
    // notifications of their new mods alongside update notifications (R7).
    public List<FollowedAuthor> FollowedAuthors { get; set; } = [];

    // OPEN-87 Part D: the mods and addons the user follows.
    public List<FollowedMod> FollowedMods { get; set; } = [];

    // sp-mod listings left out of Browse, the Author page and new-mod notifications (OPEN-30).
    public List<IgnoredMod> IgnoredMods { get; set; } = [];

    // OPEN-52 N1: updates the user chose to skip, "mod:<id>" or "addon:<id>" to the version skipped.
    public Dictionary<string, string> SkippedUpdates { get; set; } = [];

    // OPEN-64: days a version must have been out before it is offered as an update (0 = off), and the
    // "mod:<id>" / "addon:<id>" keys offered straight away regardless.
    public int UpdateWaitDays { get; set; }

    public List<string> NoUpdateWait { get; set; } = [];

    //
    // Server Map. Always present in settings.json so the shape is obvious to anyone hand-editing
    // it, even on an install that never turns the page on.
    //
    // Never null, including when a hand-edited file says "ServerMap": null - this file is offered
    // for editing, so a null written into it is a thing that happens rather than a thing to assume
    // away.
    //
    public ServerMapSettings ServerMap
    {
        get => _serverMap;
        set => _serverMap = value ?? new ServerMapSettings();
    }

    // Monitor mode. Never null, for the same reason as ServerMap above.
    public MonitorSettings Monitor
    {
        get => _monitor;
        set => _monitor = value ?? new MonitorSettings();
    }

    // Update notifications. Never null, for the same reason as ServerMap above.
    public UpdateNotificationSettings UpdateNotifications
    {
        get => _updateNotifications;
        set => _updateNotifications = value ?? new UpdateNotificationSettings();
    }

    // Whether the copies of the app on this network add up their requests to sp-mod (OPEN-102 S5).
    // Null until the user chooses: on where a server is shared or connected to. SpModUsage.NetworkChoice
    // goes before it, once any copy of the app on this PC has made one.
    public bool? AddNetworkRequests { get; set; }

    private ServerMapSettings _serverMap = new();

    private WindowSettings _window = new();

    private MonitorSettings _monitor = new();

    private UpdateNotificationSettings _updateNotifications = new();
}

//
// Where the Server Map server is and what it is trusted to be.
//
// Deliberately not derived from SptInstallPath: the address is the one the user already types into
// the SPT launcher, and the install's own http.json is stale on any Fika setup. See
// ServerMapEndpoint for why.
//
public sealed class ServerMapSettings
{
    //
    // Whether the Server map page appears in the sidebar at all.
    //
    // OFF by default and switched on deliberately, the same as the Mod footprint page: the map only
    // does anything if someone you play with runs an SPT server with the Server Map mod installed,
    // which most installs will not. A page that is empty for everyone except the people who set one
    // up is worth opting into rather than shipping to everyone.
    //
    // Kept in here rather than beside ShowModFootprintPage on AppSettings so the whole feature is
    // one object in settings.json - it is switched off and forgotten far more often than it is used.
    //
    public bool ShowPage { get; set; }

    // Host or IP as the user typed it. Empty means the feature is unconfigured, not off.
    public string? Host { get; set; }

    public int Port { get; set; } = ServerMapEndpoint.DefaultPort;

    // The port that server's TCF Mod Manager shares on, when its host picked one (OPEN-101 Q3).
    public int? AppPort { get; set; }

    // OPEN-101: this machine's app shares its server with other PCs, on SharePort or SPT's port plus one.
    public bool ShareFromApp { get; set; }

    public int? SharePort { get; set; }

    //
    // SHA-256 thumbprint of the certificate this host presented the first time it was reached.
    //
    // Recorded on first connect and compared on every later one. SPT's certificate is self-signed
    // for localhost, so it fails the chain and hostname checks at any remote address - this is the
    // only check that means anything, and clearing it re-arms trust-on-first-use.
    //
    public string? PinnedThumbprint { get; set; }

    //
    // The server's shared key, as the operator sent it. Everything except the handshake needs it.
    //
    // Stored in the clear, which is honest about what it is: not a password and not tied to an
    // identity, just the string that says you were told about this server. It reaches settings.json,
    // which the Options page already invites people to open - anyone who can read that file can
    // already read the address it goes with.
    //
    public string? SharedKey { get; set; }

    //
    // This install's identity on every server map it reports to. Generated the first time it
    // reports and never changed after, so renaming the machine moves its row rather than adding a
    // second one. Kept per install, not per server: it identifies nobody, and servers never send it
    // back out.
    //
    public string? ClientId { get; set; }

    // The name this install shows on the map. Null means the computer's own name.
    public string? DisplayName { get; set; }

    //
    // Whether this install may report to a server, answered once per server (D9). A server with no
    // entry has not been asked. Keyed on the server's certificate where there is one, so the same
    // server reached over its LAN and its WAN address is asked once, and a different certificate is
    // a different server that is asked again.
    //
    public List<ServerMapConsent> ReportConsent { get; set; } = [];

    public bool KeepUpWithServer { get; set; }

    public bool KeepUpOffered { get; set; }

    // OPEN-81 Q7: on a headless machine, restart the headless between raids so installs waiting for it can finish.
    public bool RestartHeadlessToFinish { get; set; }

    //
    // JsonIgnore because System.Text.Json serialises get-only properties by default, so these were
    // being written into settings.json - a file the Options page invites people to hand-edit, where
    // "IsConfigured": true reads as a switch you can flip and is in fact ignored on load.
    //
    [JsonIgnore]
    public bool IsConfigured => !string.IsNullOrWhiteSpace(Host);

    [JsonIgnore]
    public bool HasKey => !string.IsNullOrWhiteSpace(SharedKey);

    public ServerMapEndpoint ToEndpoint() => new(Host ?? string.Empty, Port, PinnedThumbprint, SharedKey, AppPort);
}

public sealed class ServerMapConsent
{
    // The server's pinned certificate thumbprint, or host:port for one reached before it was pinned.
    public string Server { get; set; } = "";

    public bool Allowed { get; set; }

    public DateTimeOffset AnsweredAt { get; set; }
}
