using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TCFModManager.App.Services;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;

namespace TCFModManager.App.ViewModels;

public partial class BrowseViewModel
{
    // How many matching cards make up one page, when nothing has been saved as this page's
    // default - see DefaultPageSize().
    private const int DefaultPageSizeValue = 12;

    // OPEN-12 A8: 48 and 64 too, and Endless (0) - no pager, more cards as the list nears its end.
    public List<int> PageSizeOptions { get; } = [8, DefaultPageSizeValue, 16, 24, 32, 48, 64, Converters.PageSizeLabelConverter.Endless];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEndless))]
    private int _pageSize = DefaultPageSizeValue;

    public bool IsEndless => PageSize == Converters.PageSizeLabelConverter.Endless;

    // How many cards Endless shows so far, and how many more each step adds.
    private const int EndlessStep = 24;

    private int _endlessShown = EndlessStep;

    // Endless only: the next step of cards, once the list has been scrolled near its end.
    public void LoadMore()
    {
        if (!IsEndless || Results.Count >= _filtered.Count || Results.Count < _endlessShown) return;

        _endlessShown += EndlessStep;
        _endlessAppending = true;
        try
        {
            GoToPage(1);
        }
        finally
        {
            _endlessAppending = false;
        }
    }

    private bool _endlessAppending;

    /// <summary>How many columns the results grid should show, driven by the results area's available width.</summary>
    [ObservableProperty]
    private int _columns = 1;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PreviousPageCommand))]
    [NotifyCanExecuteChangedFor(nameof(NextPageCommand))]
    private int _currentPage = 1;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NextPageCommand))]
    private int _totalPages = 1;

    public void UpdateLayoutForWidth(double availableWidth)
    {
        _lastLayoutWidth = availableWidth;
        Columns = (availableWidth / CardLayout.WidthFactor) switch
        {
            < 700 => 1,   // small
            < 1050 => 2,  // medium
            < 1400 => 3,  // large
            _ => CardLayout.Width == Core.Models.CardWidth.Narrow ? Math.Min(6, (int)(availableWidth / CardLayout.WidthFactor / 350)) : 4,
        };
    }

    private bool CanGoToPreviousPage() => CurrentPage > 1;

    [RelayCommand(CanExecute = nameof(CanGoToPreviousPage))]
    private void PreviousPage() => GoToPage(CurrentPage - 1);

    private bool CanGoToNextPage() => CurrentPage < TotalPages;

    [RelayCommand(CanExecute = nameof(CanGoToNextPage))]
    private void NextPage() => GoToPage(CurrentPage + 1);

    /// <summary>Replaces Results with exactly one page's worth of cards - never grows it, so only one page's thumbnails are ever in flight.</summary>
    // The cards on screen, with what their install looked like when each was built.
    private Dictionary<ListingKey, (BrowseCardViewModel Card, string Install)> _shownCards = [];

    // Set only while ShowInstalledChange runs: cards that may be kept as they are.
    private Dictionary<ListingKey, (BrowseCardViewModel Card, string Install)>? _reusePool;

    private void GoToPage(int page)
    {
        var sw = Stopwatch.StartNew();
        CurrentPage = Math.Clamp(page, 1, TotalPages);
        var installedVersion = AppServices.SptEnvironment.InstalledVersion;

        var pins = AppServices.ModLists.GetPins();

        // Endless shows its first _endlessShown cards; a LoadMore keeps those and adds the next step.
        var first = _endlessAppending ? Results.Count : IsEndless ? 0 : (CurrentPage - 1) * PageSize;
        var take = IsEndless ? Math.Max(0, _endlessShown - first) : PageSize;

        var listings = _filtered.Skip(first).Take(take).ToList();
        var addonRecords = listings.Any(l => l.Addon is not null) ? AddonRecords() : [];

        var cards = new List<BrowseCardViewModel>();
        var shown = _endlessAppending ? new Dictionary<ListingKey, (BrowseCardViewModel, string)>(_shownCards) : [];
        var reused = 0;
        foreach (var listing in listings)
        {
            BrowseCardViewModel card;
            string install;
            ListingKey key;

            if (listing.Addon is { } addon)
            {
                var parent = AddonListing.ModOf(addon, _modsById);
                var parentInstalled = parent is null ? null : FindInstalledMatch(parent);
                var record = addonRecords.GetValueOrDefault(addon.Id);
                key = ListingKey.Addon(addon.Id);
                install = string.Join('|', record?.Version ?? "-", InstallSignature(parentInstalled));

                if (_reusePool is not null && _reusePool.TryGetValue(key, out var keptAddon) && keptAddon.Install == install
                    && keptAddon.Card is AddonCardViewModel same && ReferenceEquals(same.Addon, addon))
                {
                    cards.Add(keptAddon.Card);
                    shown[key] = keptAddon;
                    reused++;
                    continue;
                }

                card = new AddonCardViewModel(addon, parent, parentInstalled?.InstalledVersion, record);
            }
            else
            {
                var mod = listing.Mod!;
                var installed = FindInstalledMatch(mod);
                key = ListingKey.Mod(mod.Id);
                install = InstallSignature(installed);

                if (_reusePool is not null && _reusePool.TryGetValue(key, out var kept) && kept.Install == install
                    && kept.Card is ModCardViewModel same && ReferenceEquals(same.Mod, mod))
                {
                    kept.Card.RefreshPin(pins);
                    cards.Add(kept.Card);
                    shown[key] = kept;
                    reused++;
                    continue;
                }

                card = ModCardViewModel.From(
                    mod, installedVersion, installed, _selectedLines, AppServices.SptCatalog.Releases,
                    AppServices.Addons.CountFor(mod.Id),
                    installed is null ? null : ModListPlanner.PinKeys(ModListCandidates.From(installed)),
                    _addonMatchesByMod.GetValueOrDefault(mod.Id));
            }

            card.RefreshPin(pins);
            cards.Add(card);
            shown[key] = (card, install);
            _reusePool?.TryAdd(key, (card, install));
        }

        _shownCards = shown;

        // Behind the startup screen the first page is built a couple of cards per frame (see
        // SearchAsync); with the page on screen it is replaced in one go, as it always was.
        if (IsStartingUp)
        {
            _startupFill.Apply(Results, cards);
        }
        else if (_endlessAppending)
        {
            _startupFill.Cancel();
            foreach (var card in cards) Results.Add(card);
        }
        else if (_reusePool is not null)
        {
            _startupFill.Cancel();
            ItemsSync.Apply(Results, cards);
        }
        else
        {
            _startupFill.Cancel();
            Results.Clear();
            foreach (var card in cards) Results.Add(card);
        }

        AppLog.Debug("Browse", $"GoToPage: page {CurrentPage}/{TotalPages} rendered in {sw.ElapsedMilliseconds}ms{(_reusePool is null ? "" : $", {reused} of {cards.Count} card(s) kept")}");
    }
}
