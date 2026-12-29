using System.Text.Json;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using TCFModManager.Core.SpModApi;
using Xunit;
using static TCFModManager.Core.Tests.PausingSpMod;

namespace TCFModManager.Core.Tests;

// OPEN-102 Q11: Refresh asks for what's new, says how far sp-mod's list reaches, and never puts an older listing over a newer one.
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
    private static HttpResponseMessage Newest(int page, DateTimeOffset newest)
    {
        var response = Json(JsonSerializer.Serialize(new
        {
            success = true,
            data = Enumerable.Range((page - 1) * 50, 50).Select(i => new { id = i + 1, name = "Listing", updated_at = newest.AddHours(-i) }),
            meta = new { current_page = page, last_page = 51, per_page = 50, total = 2525 },
        }));
        response.Headers.Date = Now;
        return response;
    }

    // ---- asking for what's new ----

    // Listings 1 to 60 by their number, for a read of whole days. Listing 1 is newer here than on the newest-first page.
    private static HttpResponseMessage Days(int page) => Json(JsonSerializer.Serialize(new
    {
        success = true,
        data = Enumerable.Range((page - 1) * 50 + 1, page == 1 ? 50 : 10).Select(id => new
        {
            id,
            updated_at = id == 1 ? Now.AddMinutes(5) : Now.AddHours(1 - id),
            versions = new[] { new { id, version = "1.0.0", spt_version_constraint = "~4.1.0" } },
        }),
        meta = new { current_page = page, last_page = 2 },
    }));

    [Fact]
    public async Task WhenThePageOfNewestIsNotEnoughTheDaysSinceAreReadToo()
    {
        var spMod = new PausingSpMod((_, i) => i == 0 ? Newest(1, Now) : Days(i));

        var read = await new ModCacheService(spMod.Client).FetchNewestAsync(Now.AddHours(-55));

        Assert.Collection(spMod.Asked,
            a => Assert.Contains("sort=-updated_at", a),
            a => Assert.Contains("filter[updated_between]=2026-12-25,", a),
            a => Assert.Contains("page=2", a));
        Assert.Equal(Enumerable.Range(1, 60), read.Listings.Select(m => m.Id).Order());
        Assert.Equal(Now.AddMinutes(5), read.Listings.Single(m => m.Id == 1).UpdatedAt);
        Assert.Equal(Now.AddMinutes(5), read.Newest);
        Assert.Equal(Now.AddHours(-50), read.CompleteTo);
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

    // ---- how far the answer reaches ----

    // As Cloudflare sent it on 29 Dec 2026: a saved copy over an hour old, dated and saved this second, with no Age.
    [Fact]
    public async Task ACopyIsOnlyAsNewAsTheNewestUpdateInItWhateverItsHeadersSay()
    {
        var spMod = new PausingSpMod(() =>
        {
            var answer = Newest(1, Now.AddMinutes(-89));
            answer.Headers.TryAddWithoutValidation("cf-cache-status", "HIT");
            answer.Content.Headers.LastModified = Now;
            return answer;
        });

        var read = await new ModCacheService(spMod.Client).FetchNewestAsync(Now.AddHours(-10));

        Assert.Equal(Now.AddMinutes(-89), read.Newest);
        Assert.Equal(Now.AddMinutes(-89), read.CompleteTo);
    }

    [Theory]
    [InlineData("changes")]
    [InlineData("whole")]
    public async Task ReadInAnotherOrderItIsOnlyCompleteToItsLeastRecentPage(string what)
    {
        var spMod = new PausingSpMod((_, i) => Json(JsonSerializer.Serialize(new
        {
            success = true,
            data = Enumerable.Range(i * 50, 50).Select(n => new
            {
                id = n + 1,
                updated_at = (i == 1 ? Now.AddHours(-3) : Now).AddMinutes(-n),
                versions = new[] { new { id = n, version = "1.0.0", spt_version_constraint = "~4.1.0" } },
            }),
            meta = new { last_page = 3 },
        })));
        var service = new ModCacheService(spMod.Client);

        var read = await (what == "whole" ? service.FetchAllAsync() : service.FetchChangedSinceAsync(Now));

        Assert.Equal(150, read.Listings.Count);
        Assert.Equal(Now, read.Newest);
        Assert.Equal(Now.AddHours(-3).AddMinutes(-50), read.CompleteTo);
    }

    [Fact]
    public async Task AnAnswerWithNothingInItSaysNothing()
    {
        var spMod = new PausingSpMod(() => Page(1, 1, count: 0));

        var read = await new ModCacheService(spMod.Client).FetchNewestAsync(Now.AddHours(-10));

        Assert.Null(read.Newest);
        Assert.Null(read.CompleteTo);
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
        var read = new CatalogRead<Mod>([Listing(1, Now.AddMinutes(-5), "1.0.0"), Listing(2, Now.AddDays(-1))], null, Now.AddMinutes(-5));

        var merged = CatalogMerge.Whole([held, Listing(2, Now.AddDays(-1))], read);

        Assert.Equal(["2.0.0", "1.0.0"], merged.Listings.Select(m => m.Versions![0].Version));
        Assert.False(merged.Changed);
    }

    [Fact]
    public void AListingTheCopyIsTooOldToHaveStaysAndADeletedOneGoes()
    {
        var published = Listing(3, Now.AddMinutes(-2));
        var deleted = Listing(4, Now.AddDays(-30));
        var read = new CatalogRead<Mod>([Listing(1, Now.AddMinutes(-89))], null, Now.AddMinutes(-89));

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

        var whole = CatalogMerge.Whole(merged.Listings, new CatalogRead<Addon>([AddonListing(2, Now.AddDays(-1))], null, Now.AddDays(3)));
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

    // The catalog drops the only file of a one-file release; the update check's own read keeps it.
    [Fact]
    public void AnUpdateCheckDoesNotSwapInAListingForItsOneFile()
    {
        var held = Listing(1, Now);
        var fresh = Listing(1, Now);
        fresh.Versions![0].Builds = [new ModVersionBuild()];

        Assert.Equal(0, CatalogMerge.Known([held], [fresh]).Replaced);

        fresh.Versions[0].Builds = [new ModVersionBuild(), new ModVersionBuild()];
        Assert.Equal(1, CatalogMerge.Known([held], [fresh]).Replaced);
    }

    // sp-mod sends two releases with the same version number in either order.
    [Fact]
    public void ReleasesInAnotherOrderAreNotNewOnes()
    {
        ModVersionSummary first = new() { Id = 1, Version = "1.0.0" }, second = new() { Id = 2, Version = "1.0.0" }, third = new() { Id = 3, Version = "1.0.0" };
        var held = Listing(1, Now);
        var fresh = Listing(1, Now);
        held.Versions = [first, second];
        fresh.Versions = [second, first];

        Assert.Equal(0, CatalogMerge.Changes([held], [fresh]).Released);

        fresh.Versions = [third, first];
        Assert.Equal(1, CatalogMerge.Changes([held], [fresh]).Released);

        AddonVersionSummary one = new() { Id = 1, Version = "1.0.0" }, two = new() { Id = 2, Version = "1.0.0" };
        var heldAddon = AddonListing(1, Now);
        var freshAddon = AddonListing(1, Now);
        heldAddon.Versions = [one, two];
        freshAddon.Versions = [two, one];
        Assert.Equal(0, CatalogMerge.Changes([heldAddon], [freshAddon]).Released);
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
