using System.Windows;
using TCFModManager.App.Help;
using TCFModManager.Core.Services;
using TCFModManager.App.Views;
using Wpf.Ui.Animations;
using Wpf.Ui.Controls;

namespace TCFModManager.App;

//
// Getting to a page from somewhere else: an update notification's Open (§6), which goes to
// Installed with the Show filter on "Updates available", and Review and install on the Play page
// and the Server map page, which goes to Mod lists with a server's list selected and previewed.
//
// The request can arrive before there is anywhere to go: a click on a toast after the app has
// quit starts it, and the toast's arguments can land before the main window has loaded. So the
// request is held as a flag - the window opens on Installed when it's set, and the Installed page
// takes it and sets its filter, whether that page already exists or is built by this navigation.
//
internal static class AppNavigation
{
    private static NavigationView? _navigation;

    // The page transition the sidebar was given, put back when Windows' animations come back on.
    private static Transition _transition = Transition.FadeInWithSlide;

    private static bool _showUpdatesPending;

    private static Guid? _reviewListPending;

    // Raised on the UI thread when an open Installed page should switch its filter to updates.
    public static event EventHandler? ShowUpdatesRequested;

    // True when the window should open on Installed rather than Browse.
    public static bool StartOnInstalled => _showUpdatesPending;

    // The page on screen, for the Help "?" and F1 - kept from Navigated rather than read from
    // SelectedItem, which a footer item or a Navigate(type) call doesn't always move.
    private static Type? _currentPage;

    private static string? _helpSectionPending;

    private static string? _helpTopicPending;

    // Raised on the UI thread when Help should open on a section - heard by a Help page that is
    // already on screen, where navigating to it again does nothing.
    public static event EventHandler? HelpRequested;

    // Called once the main window's navigation exists (MainWindow's Loaded).
    public static void Attach(NavigationView navigation)
    {
        _navigation = navigation;
        navigation.Navigated += (_, e) => OnNavigated(e.Page?.GetType());

        _transition = navigation.Transition;
        ApplyMotion();
        Motion.EnabledChanged += (_, _) => ApplyMotion();
    }

    //
    // No page transition while Windows' Animation effects are off (OPEN-26 R9). Transition.None is
    // the one WPF-UI's TransitionAnimationProvider skips outright; a zero duration would do the same
    // (it skips anything under 10ms) but None says so.
    //
    private static void ApplyMotion()
    {
        if (_navigation is null) return;
        _navigation.Transition = Motion.Enabled ? _transition : Transition.None;
    }

    public static Type? CurrentPage => _currentPage;

    //
    // The "?" in the title bar and F1: Help, at the section for the page that was showing. From
    // Help itself there is nowhere better to go, so it stays put.
    //
    public static void ShowHelpForCurrentPage()
    {
        if (_currentPage == typeof(HelpPage)) return;
        ShowHelp(HelpCatalog.SectionIdFor(_currentPage));
    }

    public static bool Step(int direction)
    {
        if (_navigation is null || _currentPage is null) return false;

        var pages = _navigation.MenuItems.OfType<NavigationViewItem>()
            .Where(i => i.TargetPageType is not null && i.Visibility == Visibility.Visible)
            .Select(i => i.TargetPageType!)
            .ToList();

        var at = pages.IndexOf(_currentPage);
        var next = at + direction;
        if (at < 0 || next < 0 || next >= pages.Count) return false;

        Navigate(pages[next]);
        return true;
    }

    // Any page by type - the Open button on a Help topic. The Server page goes through ShowServer.
    public static void Navigate(Type page)
    {
        if (page == typeof(ServerPage)) ShowServer();
        else _navigation?.Navigate(page);
    }

    //
    // OPEN-42: the server card, wherever it is - the Server page, or the Profile page scrolled to it
    // while the Server page's cards are there. Held like the other requests: a Profile page built by
    // the Navigate reads it as it loads, one already on screen hears ServerRequested.
    //
    private static bool _showServerPending;

    public static event EventHandler? ServerRequested;

    public static void ShowServer()
    {
        if (!AppServices.ServerPageGate.IsServerOnProfile)
        {
            _navigation?.Navigate(typeof(ServerPage));
            return;
        }

        _showServerPending = true;
        ServerRequested?.Invoke(null, EventArgs.Empty);
        _navigation?.Navigate(typeof(ProfilePage));
    }

    public static bool TakeShowServer()
    {
        var pending = _showServerPending;
        _showServerPending = false;
        return pending;
    }

    // OPEN-102 S5: Options, at the requests to sp-mod. Held the same way as ShowServer.
    private static bool _showSpModUsagePending;

    public static event EventHandler? SpModUsageRequested;

    public static void ShowSpModUsage()
    {
        _showSpModUsagePending = true;
        SpModUsageRequested?.Invoke(null, EventArgs.Empty);
        _navigation?.Navigate(typeof(OptionsPage));
    }

    public static bool TakeShowSpModUsage()
    {
        var pending = _showSpModUsagePending;
        _showSpModUsagePending = false;
        return pending;
    }

    //
    // OPEN-43: a quick play that failed away from the Profile page - Profile, at the card that says why.
    // Held the same way as ShowServer.
    //
    private static bool _showPlayProblemPending;

    public static event EventHandler? PlayProblemRequested;

    public static void ShowPlayProblem()
    {
        _showPlayProblemPending = true;
        PlayProblemRequested?.Invoke(null, EventArgs.Empty);

        if (Application.Current?.MainWindow is { } window) WindowActivation.BringForward(window);

        _navigation?.Navigate(typeof(ProfilePage));
    }

    //
    // OPEN-43: the desktop shortcut - this launch's, or a later one's passed on by SingleInstance. The
    // window comes forward on Profile (Q8) and Quick play runs, if it can.
    //
    public static void QuickPlayFromShortcut()
    {
        if (Application.Current?.MainWindow is { } window) WindowActivation.BringForward(window);
        _navigation?.Navigate(typeof(ProfilePage));

        var play = AppServices.Play;
        play.RefreshCommand.Execute(null);

        if (play.QuickPlayCommand.CanExecute(null))
        {
            AppLog.Info("Launch", "quick play from the desktop shortcut");
            play.QuickPlayCommand.Execute(null);
        }
        else
        {
            AppLog.Info("Launch", "quick play from the desktop shortcut: nothing to start (no server, already playing, or the game is running)");
        }
    }

    public static bool TakeShowPlayProblem()
    {
        var pending = _showPlayProblemPending;
        _showPlayProblemPending = false;
        return pending;
    }

    //
    // Completes once the sidebar's page transition has had time to finish. A page that refreshes on
    // every visit awaits this first, so its refresh lands on a page that has stopped moving instead
    // of stalling the animation. The transition starts before the page's Loaded, so waiting the
    // full duration from Loaded is a little longer than needed, never shorter.
    //
    public static Task AfterTransitionAsync() =>
        Motion.Enabled ? Task.Delay((_navigation?.TransitionDuration ?? 200) + 50) : Task.CompletedTask;

    // Help at one section - Getting started from the no-install banner, for one - or at one topic
    // in it, for a notice that has an answer.
    public static void ShowHelp(string sectionId, string? topicId = null)
    {
        _helpSectionPending = sectionId;
        _helpTopicPending = topicId;
        HelpRequested?.Invoke(null, EventArgs.Empty);
        _navigation?.Navigate(typeof(HelpPage));
    }

    // Consumed by the Help page: the section to open on, and the topic if one was named, once per request.
    public static (string SectionId, string? TopicId)? TakeHelpRequest()
    {
        if (_helpSectionPending is not { } section) return null;

        var topic = _helpTopicPending;
        _helpSectionPending = null;
        _helpTopicPending = null;
        return (section, topic);
    }

    //
    // Must be called on the UI thread. Sets the request first, so an Installed page built by the
    // Navigate below reads it in its constructor; an existing one hears the event instead.
    //
    public static void ShowInstalledUpdates()
    {
        _showUpdatesPending = true;
        ShowUpdatesRequested?.Invoke(null, EventArgs.Empty);

        if (Application.Current?.MainWindow is { } window) WindowActivation.BringForward(window);

        _navigation?.Navigate(typeof(InstalledPage));
    }

    //
    // Opens Mod lists on this list with its Preview already worked out. Stops there on purpose:
    // a server's list is never applied without the person seeing what it would do and pressing
    // Apply themselves.
    //
    public static void ReviewList(Guid listId)
    {
        _reviewListPending = listId;
        _navigation?.Navigate(typeof(ModListsPage));
    }

    //
    // OPEN-13: Installed with only the mods that aren't for this SPT showing - from Play's note. Held
    // like the update request: a page built by the Navigate reads it, one on screen hears the event.
    //
    private static bool _showNotForSptPending;

    public static event EventHandler? ShowNotForSptRequested;

    public static void ShowInstalledNotForSpt()
    {
        _showNotForSptPending = true;
        ShowNotForSptRequested?.Invoke(null, EventArgs.Empty);
        _navigation?.Navigate(typeof(InstalledPage));
    }

    public static bool TakeShowNotForSpt()
    {
        var pending = _showNotForSptPending;
        _showNotForSptPending = false;
        return pending;
    }

    // OPEN-52 N21: a sp-mod Mod List link pasted or dropped on the window, imported on Mod lists.
    private static string? _importLinkPending;

    public static event EventHandler? ImportListRequested;

    public static void ImportListFromLink(string link)
    {
        _importLinkPending = link;
        ImportListRequested?.Invoke(null, EventArgs.Empty);
        _navigation?.Navigate(typeof(ModListsPage));
    }

    public static string? TakeImportLink()
    {
        var pending = _importLinkPending;
        _importLinkPending = null;
        return pending;
    }

    // OPEN-92 D3: the profile Play starts once this list has been applied from its preview.
    private static (Guid ListId, string ProfileId)? _playAfterApply;

    public static void ReviewListThenPlay(Guid listId, string profileId)
    {
        _playAfterApply = (listId, profileId);
        ReviewList(listId);
    }

    public static string? TakePlayAfterApply(Guid listId)
    {
        if (_playAfterApply is not { } pending || pending.ListId != listId) return null;

        _playAfterApply = null;
        return pending.ProfileId;
    }

    public static void ForgetPlayAfterApply() => _playAfterApply = null;

    // Consumed by the Mod lists page when it loads: the list to review, once per request.
    public static Guid? TakeReviewList()
    {
        var pending = _reviewListPending;
        _reviewListPending = null;
        return pending;
    }

    //
    // OPEN-12 A4: an author's page, from any author name. Held like the other requests: the page
    // takes it as it loads, and one already on screen hears AuthorRequested instead.
    //
    private static (int Id, string? Name)? _authorPending;

    public static event EventHandler? AuthorRequested;

    public static void ShowAuthor(int authorId, string? name)
    {
        _lastAuthor = (authorId, name);
        _authorPending = (authorId, name);
        AuthorRequested?.Invoke(null, EventArgs.Empty);

        if (_currentPage == typeof(AuthorPage)) Visit(PlaceFor(typeof(AuthorPage)));
        else _navigation?.Navigate(typeof(AuthorPage));
    }

    public static (int Id, string? Name)? TakeAuthor()
    {
        var pending = _authorPending;
        _authorPending = null;
        return pending;
    }

    //
    // Browse with "By authors you follow" ticked - a new-mods notification's Open. Same shape as
    // ShowInstalledUpdates: the flag first, so a Browse page built by the navigation reads it.
    //
    private static bool _showFollowedPending;

    public static event EventHandler? ShowFollowedRequested;

    public static void ShowFollowedInBrowse()
    {
        _showFollowedPending = true;
        ShowFollowedRequested?.Invoke(null, EventArgs.Empty);

        if (Application.Current?.MainWindow is { } window) WindowActivation.BringForward(window);

        _navigation?.Navigate(typeof(BrowsePage));
    }

    public static bool TakeShowFollowed()
    {
        var pending = _showFollowedPending;
        _showFollowedPending = false;
        return pending;
    }

    // Browse with "Mods you follow" ticked - a followed-mods notification's Open (OPEN-87 D-Q8).
    private static bool _showFollowedModsPending;

    public static event EventHandler? ShowFollowedModsRequested;

    public static void ShowFollowedModsInBrowse()
    {
        _showFollowedModsPending = true;
        ShowFollowedModsRequested?.Invoke(null, EventArgs.Empty);

        if (Application.Current?.MainWindow is { } window) WindowActivation.BringForward(window);

        _navigation?.Navigate(typeof(BrowsePage));
    }

    public static bool TakeShowFollowedMods()
    {
        var pending = _showFollowedModsPending;
        _showFollowedModsPending = false;
        return pending;
    }

    //
    // Installed searched for one mod - Diagnose logs' Show the mod. Same shape as ShowInstalledUpdates.
    //
    private static string? _installedSearchPending;

    public static event EventHandler? InstalledSearchRequested;

    public static void ShowInInstalled(string modName)
    {
        _installedSearchPending = modName;
        InstalledSearchRequested?.Invoke(null, EventArgs.Empty);
        _navigation?.Navigate(typeof(InstalledPage));
    }

    public static string? TakeInstalledSearch()
    {
        var pending = _installedSearchPending;
        _installedSearchPending = null;
        return pending;
    }

    // Consumed by the Installed page: true once per request.
    public static bool TakeShowUpdates()
    {
        var pending = _showUpdatesPending;
        _showUpdatesPending = false;
        return pending;
    }

    //
    // OPEN-56 N18: Back and Forward. A place is a page, and for the author page which author. Going
    // to a place from the history doesn't record it again; the page comes back as it keeps itself.
    //
    private const int HistorySize = 50;

    private static readonly NavigationHistory<NavigationPlace> History = new(HistorySize);

    private static (int Id, string? Name)? _lastAuthor;

    private static bool _replaying;

    // Raised on the UI thread whenever the places behind or ahead change.
    public static event EventHandler? HistoryChanged;

    public static bool CanGoBack => History.CanGoBack;

    public static bool CanGoForward => History.CanGoForward;

    public static IReadOnlyList<NavigationPlace> BackPlaces => History.Back;

    public static IReadOnlyList<NavigationPlace> ForwardPlaces => History.Forward;

    public static void GoBack(int steps = 1) => GoTo(History.GoBack(steps));

    public static void GoForward(int steps = 1) => GoTo(History.GoForward(steps));

    private static void OnNavigated(Type? page)
    {
        _currentPage = page;
        if (page is not null && !_replaying) Visit(PlaceFor(page));
        Tours.TourRunner.PageShown(page);
    }

    private static NavigationPlace PlaceFor(Type page) =>
        page == typeof(AuthorPage) && _lastAuthor is { } author
            ? new NavigationPlace(page, author.Id, author.Name)
            : new NavigationPlace(page);

    private static void Visit(NavigationPlace place)
    {
        if (History.Visit(place)) HistoryChanged?.Invoke(null, EventArgs.Empty);
    }

    private static void GoTo(NavigationPlace? place)
    {
        if (place is null) return;

        if (place.AuthorId is { } id)
        {
            _lastAuthor = (id, place.AuthorName);
            _authorPending = (id, place.AuthorName);
            AuthorRequested?.Invoke(null, EventArgs.Empty);
        }

        var page = place.Page == typeof(ServerPage) && AppServices.ServerPageGate.IsServerOnProfile ? typeof(ProfilePage) : place.Page;

        _replaying = true;
        try
        {
            if (_currentPage != page) _navigation?.Navigate(page);
        }
        finally
        {
            _replaying = false;
        }

        HistoryChanged?.Invoke(null, EventArgs.Empty);
    }
}

// OPEN-56 N18: one place in the Back/Forward history.
internal sealed record NavigationPlace(Type Page, int? AuthorId = null, string? AuthorName = null);
