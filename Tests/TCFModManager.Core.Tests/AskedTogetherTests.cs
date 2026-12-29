using System.Text.Json;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using TCFModManager.Core.SpModApi;
using Xunit;
using static TCFModManager.Core.Tests.PausingSpMod;

namespace TCFModManager.Core.Tests;

// OPEN-102 S6: what used to be asked about one mod at a time.
public class AskedTogetherTests
{
    private static HttpResponseMessage Listing(params object[] data) =>
        Json(JsonSerializer.Serialize(new { success = true, data, meta = new { current_page = 1, last_page = 1 } }));

    // ---- older releases (Q15) ----

    [Theory]
    [InlineData("4.1.7", "4.1.7")]
    [InlineData("5.0.2", "~5.0.0")]
    [InlineData("5.0.2-BE", "~5.0.0")]
    public void SpModsFilterOnlyKnowsTheReleasesItPublished(string installed, string filter)
    {
        SptRelease[] published = [new(new Version(5, 0, 1), "5.0.1"), new(new Version(4, 1, 7), "4.1.7")];

        Assert.Equal(filter, OlderReleaseLookup.FilterFor(installed, published));
    }

    [Fact]
    public async Task OneRequestSaysWhichModsHaveARelease()
    {
        var spMod = new PausingSpMod(() => Listing(new { id = 7 }, new { id = 9 }, new { id = 555 }));

        var having = await new OlderReleaseLookup(spMod.Client).HavingOneAsync([7, 8, 9], "4.1.7");

        Assert.Equal([7, 9], having.Order());
        Assert.Equal("/api/v0/mods?filter[id]=7,8,9&filter[spt_version]=4.1.7&fields=id&per_page=50", Assert.Single(spMod.Asked));
    }

    [Fact]
    public async Task OnlyTheReleasesThatFitComeBack()
    {
        var spMod = new PausingSpMod(() => Listing(
            new { id = 3, version = "2.0.0", spt_version_constraint = "~5.0.0" },
            new { id = 2, version = "1.1.0", spt_version_constraint = "~4.1.0" }));

        Assert.Equal(["1.1.0"], (await new OlderReleaseLookup(spMod.Client).FittingAsync(7, "4.1.7")).Select(v => v.Version));
    }

    // ---- downloads (F23) ----

    private static object ModWith(int id, params string[] versions) => new
    {
        id,
        versions = versions.Select((v, i) => new { id = id * 100 + i, version = v, link = $"https://example.test/{id}/{v}" }),
    };

    [Fact]
    public async Task UpdatesQueuedTogetherAreLookedUpWithOneRequest()
    {
        var spMod = new PausingSpMod(() => Listing(ModWith(1, "2.0.0", "1.0.0"), ModWith(2, "3.0.0")));
        var versions = new VersionsTogether(spMod.Client, [1, 2]);

        var found = await Task.WhenAll(versions.FindAsync(1, "1.0.0"), versions.FindAsync(2, "3.0.0"));

        Assert.Equal(["https://example.test/1/1.0.0", "https://example.test/2/3.0.0"], found.Select(v => v!.Link));
        Assert.Contains("filter[id]=1,2", Assert.Single(spMod.Asked));
    }

    [Fact]
    public async Task AReleaseTheListingLeavesOutIsLookedUpByItself()
    {
        var spMod = new PausingSpMod((request, _) => request.RequestUri!.AbsolutePath.EndsWith("/versions", StringComparison.Ordinal)
            ? Listing(new { id = 9, version = "0.1.0", link = "https://example.test/old" })
            : Listing(ModWith(1, "2.0.0"), ModWith(2, "3.0.0")));

        var found = await new VersionsTogether(spMod.Client, [1, 2]).FindAsync(1, "0.1.0");

        Assert.Equal("https://example.test/old", found?.Link);
        Assert.Equal(2, spMod.Asked.Count);
    }

    [Fact]
    public async Task OneUpdateIsLookedUpAsBefore()
    {
        var spMod = new PausingSpMod(() => Listing(new { id = 9, version = "2.0.0", link = "https://example.test/x" }));

        await new VersionsTogether(spMod.Client, [1]).FindAsync(1, "2.0.0");

        Assert.StartsWith("/api/v0/mod/1/versions", Assert.Single(spMod.Asked));
    }

    [Fact]
    public async Task ABatchSpModHoldsUpIsNotTriedOneByOne()
    {
        var spMod = new PausingSpMod(() => Blocked(3600));

        await Assert.ThrowsAsync<SpModApiRateLimitedException>(() => new VersionsTogether(spMod.Client, [1, 2]).FindAsync(1, "2.0.0"));

        Assert.Single(spMod.Asked);
    }

    [Fact]
    public async Task ABatchThatFailsLeavesEachToItself()
    {
        var spMod = new PausingSpMod((request, _) => request.RequestUri!.AbsolutePath.EndsWith("/versions", StringComparison.Ordinal)
            ? Listing(new { id = 9, version = "2.0.0", link = "https://example.test/x" })
            : new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError) { Content = new StringContent("") });
        var versions = new VersionsTogether(spMod.Client, [1, 2]);

        Assert.Equal("2.0.0", (await versions.FindAsync(1, "2.0.0"))?.Version);
        Assert.Equal("2.0.0", (await versions.FindAsync(2, "2.0.0"))?.Version);
        Assert.Equal(3, spMod.Asked.Count);
    }

    // ---- the app's own update check (F22) ----

    [Fact]
    public async Task TheAppsUpdateCheckIsOneRequest()
    {
        var spMod = new PausingSpMod(() => Listing(new { id = 1, version = "9.9.9", link = "https://example.test/app" }));

        var update = await new AppUpdateService(spMod.Client).CheckAsync();

        Assert.Equal(SelfMod.ModPageUrl, update?.ModPageUrl);
        Assert.Single(spMod.Asked);
    }
}
