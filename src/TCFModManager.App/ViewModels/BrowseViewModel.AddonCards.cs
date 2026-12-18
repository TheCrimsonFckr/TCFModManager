using CommunityToolkit.Mvvm.Input;
using TCFModManager.App.Localization;
using TCFModManager.App.Services;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;

namespace TCFModManager.App.ViewModels;

public partial class BrowseViewModel
{
    // One entry in the filtered list: a mod or an addon (OPEN-89 D1).
    private readonly record struct BrowseListing(Mod? Mod, Addon? Addon);

    private Dictionary<int, Mod> _modsById = [];

    private static Dictionary<int, Mod> ModsById()
    {
        var byId = new Dictionary<int, Mod>();
        foreach (var mod in AppServices.ModCache.AllMods) byId.TryAdd(mod.Id, mod);
        return byId;
    }

    private static Dictionary<int, InstalledModRecord> AddonRecords()
    {
        var byId = new Dictionary<int, InstalledModRecord>();
        foreach (var record in AppServices.InstallManifest.Snapshot().Mods)
            if (record.IsAddon) byId.TryAdd(record.ModId, record);

        foreach (var link in AppServices.ModLinks.Load().AddonFiles)
            if (!byId.ContainsKey(link.AddonId))
                byId[link.AddonId] = LinkedAddons.Record(link.AddonId, [.. link.Files], Strings.Common_Unknown);

        return byId;
    }

    private static DateTimeOffset AddonNewestDate(Addon addon) =>
        addon.Versions?.Select(v => v.PublishedAt).Where(d => d is not null).DefaultIfEmpty(null).Max()
        ?? AddonListing.PublishedDate(addon)
        ?? DateTimeOffset.MinValue;

    private List<BrowseListing> Sort(IEnumerable<BrowseListing> listings, string? installedSptVersion) => SelectedSortOption.Value switch
    {
        ModSortOrder.LastUpdated => listings
            .OrderByDescending(l => l.Mod is { } m ? LastUpdatedDate(m, installedSptVersion) : AddonListing.UpdatedDate(l.Addon!) ?? DateTimeOffset.MinValue)
            .ToList(),
        ModSortOrder.MostDownloaded => listings.OrderByDescending(Downloads).ToList(),
        ModSortOrder.MostFavourited => listings
            .OrderByDescending(l => l.Mod is not null)
            .ThenByDescending(l => l.Mod?.FavouritesCount ?? 0)
            .ThenByDescending(Downloads)
            .ToList(),
        // Endorsements are new enough that only a few dozen mods have any at all and the counts
        // are in the low tens, so the overwhelming majority tie on 0. Downloads break the tie to
        // keep that long tail in a sensible order instead of an arbitrary one.
        ModSortOrder.MostEndorsed => listings
            .OrderByDescending(l => l.Mod is not null || l.Addon?.EndorsementsCount is not null)
            .ThenByDescending(l => l.Mod is { } m ? m.EndorsementsCount ?? 0 : l.Addon?.EndorsementsCount ?? 0)
            .ThenByDescending(Downloads)
            .ToList(),
        // Newest - by the most recent release that runs on the installed SPT, so a mod that
        // shipped an update today sorts above an older mod that happened to be created more
        // recently, while an update for an SPT line this install isn't on doesn't count as new.
        _ => listings
            .OrderByDescending(l => l.Mod is { } m ? NewestReleaseDate(m, installedSptVersion) : AddonNewestDate(l.Addon!))
            .ToList(),
    };

    private static int Downloads(BrowseListing listing) => listing.Mod?.Downloads ?? listing.Addon?.Downloads ?? 0;

    private AddonListingCriteria AddonCriteria(
        string query, bool titleOnly, DateTime? publishedFrom, DateTime? publishedUntil, DateTime? updatedFrom, DateTime? updatedUntil, Func<Mod, bool> modPasses)
    {
        var records = IsOn(ModAttributeFilter.HideInstalled) ? AddonRecords() : null;

        return new AddonListingCriteria
        {
            Query = query,
            TitleOnly = titleOnly,
            PublishedFrom = publishedFrom,
            PublishedUntil = publishedUntil,
            UpdatedFrom = updatedFrom,
            UpdatedUntil = updatedUntil,
            HideAds = IsOn(ModAttributeFilter.HideAds),
            HideInstalled = records is not null,
            IgnoredOnly = IsOn(ModAttributeFilter.IgnoredOnly),
            FollowedOnly = IsOn(ModAttributeFilter.FollowedMods),
            ByFollowedAuthorsOnly = IsOn(ModAttributeFilter.ByFollowedAuthors),
            HidesAddons = SelectedFeaturedFilter.Value == FeaturedFilter.Only
                || IsOn(ModAttributeFilter.HasAddons)
                || IsOn(ModAttributeFilter.HasDependencies),
            ModPasses = modPasses,
            IsInstalled = id => records?.ContainsKey(id) == true,
            IsIgnored = AppServices.Ignored.IsIgnored,
            IsFollowed = id => AppServices.FollowedMods.IsFollowing(id, isAddon: true),
            IsByFollowedAuthor = AppServices.Followed.IsByFollowed,
        };
    }

    // The addon on its own (OPEN-36 D3), or a detached addon's sp-mod page (D6).
    private void OpenAddon(Addon addon, Mod? parent)
    {
        if (parent is not null)
        {
            AppServices.ModDetailsOverlay.ShowAddon(addon, parent, FindInstalledMatch(parent)?.InstalledVersion);
            return;
        }

        if (!string.IsNullOrWhiteSpace(addon.DetailUrl)) MarkupActions.OpenInBrowser(addon.DetailUrl);
    }

    public void OpenAddonCard(AddonCardViewModel? card)
    {
        if (card is not null) OpenAddon(card.Addon, card.Parent);
    }

    [RelayCommand]
    private async Task OpenAddonParentAsync(BrowseCardViewModel? card)
    {
        if (card is AddonCardViewModel { Parent: { } parent }) await LoadDetailsAsync(parent);
    }

    [RelayCommand]
    private void MenuAddonDetails(AddonCardViewModel? card) => OpenAddonCard(card);

    [RelayCommand]
    private void MenuAddonInstall(AddonCardViewModel? card)
    {
        if (card?.Row.InstallCommand is { } install && install.CanExecute(null)) install.Execute(null);
        else if (card?.Row.BlockedReason is { } reason) StatusMessage = reason;
    }

    [RelayCommand]
    private void MenuAddonOpenPage(AddonCardViewModel? card)
    {
        if (card?.Addon.DetailUrl is { Length: > 0 } url) MarkupActions.OpenInBrowser(url);
    }

    [RelayCommand]
    private void MenuAddonCopyLink(AddonCardViewModel? card)
    {
        if (card?.Addon.DetailUrl is { Length: > 0 } url)
            CopyToClipboard(url, Text(Strings.Browse_LinkCopiedFormat, card.Name));
    }

    [RelayCommand]
    private void MenuAddonCopyName(AddonCardViewModel? card) => Behaviors.CopyText.Copy(card?.Name);

    [RelayCommand]
    private void MenuAddonFollow(AddonCardViewModel? card)
    {
        if (card is null) return;
        var unignored = AppServices.FollowedMods.Set(card.Addon.Id, isAddon: true, card.Name, follow: true,
            FollowedModAnnouncer.NewestFor(card.Addon));
        StatusMessage = Text(Strings.Follow_FollowedFormat, card.Name, Strings.Filter_More, Strings.Filter_FollowedMods);
        if (unignored) StatusMessage = string.Join(Strings.Common_SentenceSeparator, StatusMessage, Text(Strings.Follow_AlsoUnignoredFormat, card.Name));
    }

    [RelayCommand]
    private void MenuAddonUnfollow(AddonCardViewModel? card)
    {
        if (card is null) return;
        AppServices.FollowedMods.Set(card.Addon.Id, isAddon: true, card.Name, follow: false);
        StatusMessage = Text(Strings.Follow_UnfollowedFormat, card.Name);
    }

    [RelayCommand]
    private void MenuAddonIgnore(AddonCardViewModel? card)
    {
        if (card is null) return;
        var unfollowed = AppServices.Ignored.Set(card.Addon.Id, card.Name, ignore: true, isAddon: true);
        StatusMessage = Text(Strings.Browse_IgnoredFormat, card.Name, Strings.Filter_More, Strings.Filter_IgnoredOnly);
        if (unfollowed) StatusMessage = string.Join(Strings.Common_SentenceSeparator, StatusMessage, Text(Strings.Follow_AlsoUnfollowedFormat, card.Name));
    }

    [RelayCommand]
    private void MenuAddonStopIgnoring(AddonCardViewModel? card)
    {
        if (card is null) return;
        AppServices.Ignored.Set(card.Addon.Id, card.Name, ignore: false, isAddon: true);
        StatusMessage = Text(Strings.Browse_UnignoredFormat, card.Name);
    }
}
