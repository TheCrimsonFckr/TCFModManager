using System.Net.Http.Headers;
using System.Text.Json;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using TCFModManager.Core.SpModApi;
using Xunit;
using static TCFModManager.Core.Tests.PausingSpMod;

namespace TCFModManager.Core.Tests;

// OPEN-102 Q11: Refresh asks for what's new, says how old sp-mod's list is, and never puts an older listing over a newer one.
public class CatalogRefreshTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 21, 42, 0, TimeSpan.Zero);

    private static Mod Listing(int id, DateTimeOffset? updated, string version = "1.0.0", string spt = "~4.1.0") => new()
    {
        Id = id,
        Name = $"Mod {id}",
        UpdatedAt = updated,
        Versions = [new ModVersionSummary { Id = id * 10, Version = version, SptVersionConstraint = spt }],
    };

    private static Addon AddonListing(int id, DateTimeOffset? updated, string version = "1.0.0") => new()
    {
        Id = id,
        Name = $"Addon {id}",
        UpdatedAt = updated,
        Versions = [new AddonVersionSummary { Id = id * 10, Version = version }],
    };

    // fifty listings to a page, an hour between each, starting at newest
    private static HttpResponseMessage Newest(int page, DateTimeOffset newest, TimeSpan? age = null, string status = "HIT")
    {
        var response = Json(JsonSerializer.Serialize(new
        {
            success = true,
            data = Enumerable.Range((page - 1) * 50, 50).Select(i => new { id = i + 1, name = "Listing", updated_at = newest.AddHours(-i) }),
            meta = new { current_page = page, last_page = 51, per_page = 50, total = 2525 },
        }));
        response.Headers.Date = Now;
        response.Headers.TryAddWithoutValidation("cf-cache-status", age is null ? "MISS" : status);
        if (age is not null) response.Headers.Age = age;
        return response;
    }

    // ---- asking for what's new ----

    [Fact]
    public async Task ItStopsAtThePageThatReachesWhatIsAlreadyKnown()
    {
        var spMod = new PausingSpMod((_, i) => Newest(i + 1, Now));

        var read = await new ModCacheService(spMod.Client).FetchNewestAsync(Now.AddHours(-70));

        Assert.Equal(2, spMod.Asked.Count);
        Assert.All(spMod.Asked, a => Assert.Contains("sort=-updated_at", a));
        Assert.Equal(100, read.Listings.Count);
    }

    [Fact]
    public async Task OnePageIsEnoughWhenLittleChanged()
    {
        var spMod = new PausingSpMod((_, i) => Newest(i + 1, Now));

        await new ModCacheService(spMod.Client).FetchNewestAsync(Now.AddHours(-10));

        Assert.Single(spMod.Asked);
    }

    [Fact]
    public async Task AListingThatNoLongerReachesTheFloorStaysInTheAnswer()
    {
        var spMod = new PausingSpMod(() => Json("""
            {"success":true,"data":[{"id":7,"updated_at":"2026-12-28T21:00:00Z","versions":[{"id":70,"version":"1.0.0","spt_version_constraint":"~2.3.0"}]}],"meta":{"last_page":1}}
            """));

        Assert.Equal([7], (await new ModCacheService(spMod.Client).FetchNewestAsync(Now.AddDays(-1))).Listings.Select(m => m.Id));
    }

    [Fact]
    public async Task AddonsAreAskedForByDateAsSpModDoesNotSortThem()
    {
        var spMod = new PausingSpMod(() => Page(1, 1, count: 18));

        var read = await new AddonCacheService(spMod.Client).FetchChangedSinceAsync(new DateTimeOffset(2026, 12, 28, 21, 42, 0, TimeSpan.Zero));

        Assert.Equal(18, read.Listings.Count);
        Assert.Contains("filter[updated_between]=2026-12-27,", Assert.Single(spMod.Asked));
    }

    // ---- how old the answer is ----

    [Fact]
    public async Task ASavedCopySaysWhenItWasMade()
    {
        var spMod = new PausingSpMod(() => Newest(1, Now, age: TimeSpan.FromMinutes(11)));

        var read = await new ModCacheService(spMod.Client).FetchNewestAsync(Now.AddHours(-10));

        Assert.Equal(TimeSpan.FromMinutes(11), read.Age);
        Assert.Equal(Now.AddMinutes(-11), read.CompleteTo);
    }

    [Fact]
    public async Task AFreshAnswerIsAsOfNow()
    {
        var spMod = new PausingSpMod(() => Newest(1, Now));

        var read = await new ModCacheService(spMod.Client).FetchNewestAsync(Now.AddHours(-10));

        Assert.Equal(TimeSpan.Zero, read.Age);
        Assert.Equal(Now, read.CompleteTo);
    }

    [Theory]
    [InlineData("HIT", 5, 5)]
    [InlineData("MISS", 5, 0)]
    [InlineData("HIT", null, null)]
    public void ACopyWithNoAgeGoesByWhenCloudflareSavedIt(string status, int? savedMinutesAgo, int? ageMinutes)
    {
        var response = Json("{}");
        response.Headers.Date = Now;
        response.Headers.TryAddWithoutValidation("cf-cache-status", status);
        if (savedMinutesAgo is { } saved) response.Content.Headers.LastModified = Now.AddMinutes(-saved);

        Assert.Equal(ageMinutes is { } age ? TimeSpan.FromMinutes(age) : null, SpModCopy.Of(response)?.Age);
    }

    [Fact]
    public async Task AReadIsOnlyAsNewAsItsOldestPage()
    {
        var spMod = new PausingSpMod((_, i) => Newest(i + 1, Now, age: TimeSpan.FromMinutes(i == 0 ? 11 : 4)));

        var read = await new ModCacheService(spMod.Client).FetchNewestAsync(Now.AddHours(-70));

        Assert.Equal(TimeSpan.FromMinutes(11), read.Age);
        Assert.Equal(Now.AddMinutes(-11), read.CompleteTo);
    }

    // Page 2 saved before page 1: a listing pushed from the first page to the second in between is on neither.
    [Fact]
    public async Task APageOlderThanTheOneBeforeItMayHaveLeftAGap()
    {
        var spMod = new PausingSpMod((_, i) => Newest(i + 1, Now, age: TimeSpan.FromMinutes(i == 0 ? 0 : 11)));

        var read = await new ModCacheService(spMod.Client).FetchNewestAsync(Now.AddHours(-70));

        Assert.Null(read.CompleteTo);
        Assert.Equal(TimeSpan.FromMinutes(11), read.Age);
    }

    // ---- never an older listing over a newer one (F14) ----

    [Fact]
    public void ANewerListingIsNotReplacedByAnOlderCopyOfIt()
    {
        var held = Listing(1, Now, "2.0.0");

        var merged = CatalogMerge.Changes([held], [Listing(1, Now.AddMinutes(-5), "1.0.0")]);

        Assert.Same(held, Assert.Single(merged.Listings));
        Assert.False(merged.Changed);
        Assert.Equal(1, merged.Older);
    }

    [Fact]
    public void AWholeReadKeepsTheNewerListingToo()
    {
        var held = Listing(1, Now, "2.0.0");
        var read = new CatalogRead<Mod>([Listing(1, Now.AddMinutes(-5), "1.0.0"), Listing(2, Now.AddDays(-1))], Now.AddMinutes(-11), TimeSpan.FromMinutes(11));

        var merged = CatalogMerge.Whole([held, Listing(2, Now.AddDays(-1))], read);

        Assert.Equal(["2.0.0", "1.0.0"], merged.Listings.Select(m => m.Versions![0].Version));
        Assert.False(merged.Changed);
    }

    [Fact]
    public void AListingPublishedAfterTheCopyWasMadeStaysAndADeletedOneGoes()
    {
        var published = Listing(3, Now.AddMinutes(-2));
        var deleted = Listing(4, Now.AddDays(-30));
        var read = new CatalogRead<Mod>([Listing(1, Now.AddDays(-1))], Now.AddMinutes(-11), TimeSpan.FromMinutes(11));

        var merged = CatalogMerge.Whole([Listing(1, Now.AddDays(-1)), published, deleted], read);

        Assert.Equal([1, 3], merged.Listings.Select(m => m.Id));
        Assert.Equal(1, merged.Dropped);
    }

    [Fact]
    public void WhatChangedIsReplacedAddedOrDroppedInPlace()
    {
        Mod[] held = [Listing(1, Now.AddDays(-2)), Listing(2, Now.AddDays(-2)), Listing(3, Now.AddDays(-2)), Listing(4, Now.AddDays(-2))];

        var merged = CatalogMerge.Changes(held,
        [
            Listing(9, Now), Listing(8, Now, spt: "~2.3.0"), Listing(3, Now, spt: "~2.3.0"), Listing(2, Now, "1.1.0"), Listing(1, Now),
        ]);

        Assert.Equal([1, 2, 4, 9], merged.Listings.Select(m => m.Id));
        Assert.Equal("1.1.0", merged.Listings[1].Versions![0].Version);
        Assert.Equal((2, 1, 1, 1), (merged.Replaced, merged.Released, merged.Added, merged.Dropped));
        Assert.True(merged.Changed);
    }

    [Fact]
    public void AListingWithNoDateIsTakenAsSpModSendsIt()
    {
        var merged = CatalogMerge.Changes([Listing(1, Now, "2.0.0")], [Listing(1, null, "2.1.0")]);

        Assert.Equal("2.1.0", merged.Listings[0].Versions![0].Version);
    }

    [Fact]
    public void AddonsKeepToTheSameRules()
    {
        var merged = CatalogMerge.Changes(
            [AddonListing(1, Now, "2.0.0"), AddonListing(2, Now.AddDays(-1))],
            [AddonListing(1, Now.AddMinutes(-5)), AddonListing(2, Now, "1.1.0"), AddonListing(3, Now)]);

        Assert.Equal(["2.0.0", "1.1.0", "1.0.0"], merged.Listings.Select(a => a.Versions![0].Version));

        var whole = CatalogMerge.Whole(merged.Listings, new CatalogRead<Addon>([AddonListing(2, Now.AddDays(-1))], Now.AddDays(1), TimeSpan.Zero));
        Assert.Equal("1.1.0", Assert.Single(whole.Listings).Versions![0].Version);
    }

    [Fact]
    public void AnUpdateCheckOnlySwapsInWhatIsHeldAndHasNewReleases()
    {
        Mod[] held = [Listing(1, Now), Listing(2, Now), Listing(3, Now, "2.0.0")];
        var merged = CatalogMerge.Known(held,
            [Listing(1, Now.AddMinutes(1)), Listing(2, Now.AddMinutes(1), "1.1.0"), Listing(3, Now.AddMinutes(-1), "1.9.0"), Listing(4, Now)]);

        Assert.Equal((1, 1, 0), (merged.Replaced, merged.Older, merged.Added));
        Assert.Same(held[0], merged.Listings[0]);
        Assert.Equal(["1.0.0", "1.1.0", "2.0.0"], merged.Listings.Select(m => m.Versions![0].Version));
    }

    // ---- kept between launches ----

    [Fact]
    public void TheCatalogFileKeepsHowFarItsReadsReach()
    {
        var path = Path.Combine(AppPaths.DataDirectory, "modCache.json");
        var backup = File.Exists(path) ? File.ReadAllText(path) : null;
        try
        {
            var store = new ModCacheStore();
            store.Save([Listing(1, Now)], Now, Now.AddDays(-1), Now.AddMinutes(-11));
            var loaded = store.Load()!;

            Assert.Equal((Now, Now.AddDays(-1), Now.AddMinutes(-11)), (loaded.FetchedAt, loaded.FullReadAt, loaded.CompleteTo));

            File.WriteAllText(path, File.ReadAllText(path).Replace("completeTo", "unknown", StringComparison.OrdinalIgnoreCase));
            Assert.Null(new ModCacheStore().Load()!.CompleteTo);
        }
        finally
        {
            if (backup is null) File.Delete(path);
            else File.WriteAllText(path, backup);
        }
    }
}
