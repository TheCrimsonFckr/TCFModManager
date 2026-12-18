using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

// OPEN-89 D4/D6: Browse's filters on addon cards.
public class AddonListingTests
{
    private static readonly Mod Satellite = new() { Id = 3373, Name = "Satellite" };
    private static readonly Mod Other = new() { Id = 116, Name = "Mod 116" };

    private static readonly Dictionary<int, Mod> Mods = new() { [Satellite.Id] = Satellite, [Other.Id] = Other };

    private static Addon Make(int id, string name, int? modId = 3373, bool detached = false) => new()
    {
        Id = id,
        Name = name,
        Slug = name.ToLowerInvariant().Replace(' ', '-'),
        ModId = modId,
        IsDetached = detached,
        Owner = new Owner { Id = 1, Name = "Ozen" },
        PublishedAt = new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero),
        UpdatedAt = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero),
    };

    private static List<int> Ids(IEnumerable<Addon> addons) => [.. addons.Select(a => a.Id)];

    [Fact]
    public void Search_UsesTheAddonsOwnNameAndAuthors()
    {
        Addon[] all = [Make(244, "Tutorial Backport Map"), Make(245, "Scribbles")];

        Assert.Equal([244], Ids(AddonListing.Filter(all, Mods, new() { Query = "backport" })));
        Assert.Equal([244, 245], Ids(AddonListing.Filter(all, Mods, new() { Query = "@ozen" })));
        Assert.Equal([244, 245], Ids(AddonListing.Filter(all, Mods, new() { Query = "" })));
        Assert.Empty(AddonListing.Filter(all, Mods, new() { Query = "satellite" }));
    }

    [Fact]
    public void Dates_AreTheAddonsOwn()
    {
        Addon[] all = [Make(244, "A")];

        Assert.Single(AddonListing.Filter(all, Mods, new() { UpdatedFrom = new DateTime(2026, 11, 1) }));
        Assert.Empty(AddonListing.Filter(all, Mods, new() { PublishedFrom = new DateTime(2026, 7, 1) }));
    }

    [Fact]
    public void HideAdsAndHideInstalled_AreTheAddonsOwn()
    {
        var ads = Make(1, "Ads");
        ads.ContainsAds = true;
        Addon[] all = [ads, Make(2, "Installed"), Make(3, "Neither")];

        Assert.Equal([2, 3], Ids(AddonListing.Filter(all, Mods, new() { HideAds = true })));
        Assert.Equal([1, 3], Ids(AddonListing.Filter(all, Mods, new() { HideInstalled = true, IsInstalled = id => id == 2 })));
    }

    [Fact]
    public void ModLevelFilters_AskTheAddonsMod()
    {
        Addon[] all = [Make(1, "Of satellite"), Make(2, "Of 116", modId: 116)];

        Assert.Equal([1], Ids(AddonListing.Filter(all, Mods, new() { ModPasses = m => m.Id == 3373 })));
    }

    [Fact]
    public void ModOnlyFilters_HideAddons()
    {
        Assert.Empty(AddonListing.Filter([Make(1, "A")], Mods, new() { HidesAddons = true }));
    }

    [Fact]
    public void ADetachedAddon_OrOneWhoseModIsntCached_ShowsWheneverItMatches()
    {
        Addon[] all = [Make(1, "Detached", modId: null, detached: true), Make(2, "Unknown mod", modId: 999)];

        Assert.Equal([1, 2], Ids(AddonListing.Filter(all, Mods, new() { ModPasses = _ => false })));
    }

    [Fact]
    public void Ignored_IsTheAddonsOwnEntryOrItsMods_AndAddon116IsNotMod116()
    {
        Addon[] all = [Make(116, "Addon 116"), Make(2, "Of ignored mod", modId: 116), Make(3, "Plain")];
        var ignoredMod116 = new AddonListingCriteria { IsIgnored = k => k == ListingKey.Mod(116) };

        Assert.Equal([116, 3], Ids(AddonListing.Filter(all, Mods, ignoredMod116)));
        Assert.Equal([2], Ids(AddonListing.Filter(all, Mods, ignoredMod116 with { IgnoredOnly = true })));

        var ignoredAddon116 = new AddonListingCriteria { IsIgnored = k => k == ListingKey.Addon(116) };
        Assert.Equal([2, 3], Ids(AddonListing.Filter(all, Mods, ignoredAddon116)));
    }

    [Fact]
    public void FollowedAndFollowedAuthors_AreTheAddonsOwn()
    {
        Addon[] all = [Make(1, "A"), Make(2, "B")];

        Assert.Equal([2], Ids(AddonListing.Filter(all, Mods, new() { FollowedOnly = true, IsFollowed = id => id == 2 })));
        Assert.Equal([1], Ids(AddonListing.Filter(all, Mods, new() { ByFollowedAuthorsOnly = true, IsByFollowedAuthor = a => a.Id == 1 })));
    }

    [Fact]
    public void UpdatedDate_FallsBackToTheNewestRelease_ThenPublished()
    {
        var a = Make(1, "A");
        a.UpdatedAt = null;
        a.Versions = [new() { PublishedAt = new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero) }, new() { PublishedAt = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero) }];
        Assert.Equal(new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero), AddonListing.UpdatedDate(a));

        a.Versions = null;
        Assert.Equal(a.PublishedAt, AddonListing.UpdatedDate(a));
    }
}
