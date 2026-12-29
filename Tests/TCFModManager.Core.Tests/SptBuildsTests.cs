using System.Net;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using TCFModManager.Core.SpModApi;
using Xunit;

namespace TCFModManager.Core.Tests;

public class SptBuildsTests
{
    // /mod/1619/versions?filter[version]=5.0.0, captured 2026-12-23.
    private const string LotsOfLoot = """
        {"success":true,"data":[{"id":17849,"hub_id":null,"version":"5.0.0","description":"",
        "link":"https://sp-mod.com/mod/download/1619/lots-of-loot-redux/5.0.0","content_length":120564,
        "spt_version_constraint":"~4.1.0 || ~5.0.0","downloads":1977,"fika_compatibility":"compatible",
        "published_at":"2026-12-22T13:03:00.000000Z","created_at":"2026-12-22T12:10:54.000000Z","updated_at":"2026-12-22T18:08:26.000000Z",
        "builds":[
        {"id":33071,"link":"https://sp-mod.com/mod/download/1619/lots-of-loot-redux/5.0.0/33071","content_length":120564,"spt_version_constraint":"~4.1.0","verification_status":"passed"},
        {"id":33072,"link":"https://sp-mod.com/mod/download/1619/lots-of-loot-redux/5.0.0/33072","content_length":126286,"spt_version_constraint":"~5.0.0","verification_status":"passed"}]}],
        "links":{},"meta":{}}
        """;

    private static async Task<ModVersion> LotsOfLootAsync()
    {
        using var client = new SpModApiClient(new HttpClient(new FakeHttpMessageHandler(HttpStatusCode.OK, LotsOfLoot)));
        return (await client.FindModVersionAsync("1619", "5.0.0"))!;
    }

    private static ModVersion Version(params (int Id, string? Constraint)[] builds) => new()
    {
        Id = 1,
        Version = "1.0.0",
        Link = "https://example.test/1.0.0",
        ContentLength = 1,
        SptVersionConstraint = string.Join(" || ", builds.Select(b => b.Constraint)),
        Builds = [.. builds.Select(b => new ModVersionBuild
        {
            Id = b.Id,
            Link = $"https://example.test/1.0.0/{b.Id}",
            ContentLength = b.Id * 100,
            SptVersionConstraint = b.Constraint,
        })],
    };

    [Theory]
    [InlineData("5.0.0", 33072, 126286)]
    [InlineData("4.1.7", 33071, 120564)]
    public async Task TakesTheFileForTheInstalledSpt(string spt, int build, long size)
    {
        var version = SptBuilds.For(await LotsOfLootAsync(), spt);

        Assert.Equal($"https://sp-mod.com/mod/download/1619/lots-of-loot-redux/5.0.0/{build}", version.Link);
        Assert.Equal(size, version.ContentLength);
        Assert.Equal(17849, version.Id);
        Assert.Equal("5.0.0", version.Version);
        Assert.Equal("~4.1.0 || ~5.0.0", version.SptVersionConstraint);
    }

    [Theory]
    [InlineData("4.0.13")]
    [InlineData(null)]
    public async Task KeepsTheVersionsOwnLinkWhenNoneFits(string? spt)
    {
        var version = await LotsOfLootAsync();

        Assert.Null(SptBuilds.Pick(version, spt));
        Assert.Same(version, SptBuilds.For(version, spt));
    }

    [Fact]
    public async Task LeavesTheOriginalAlone()
    {
        var version = await LotsOfLootAsync();

        SptBuilds.For(version, "5.0.0");

        Assert.Equal("https://sp-mod.com/mod/download/1619/lots-of-loot-redux/5.0.0", version.Link);
        Assert.Equal(120564, version.ContentLength);
    }

    [Fact]
    public async Task PicksAgainFromAPickedVersion()
    {
        var picked = SptBuilds.For(await LotsOfLootAsync(), "5.0.0");

        Assert.Equal(33071, SptBuilds.Pick(picked, "4.1.7")?.Id);
    }

    [Theory]
    [InlineData("5.0.0", 1)]
    [InlineData("4.1.7", 2)]
    [InlineData("4.1.5", null)]
    public void DoesNotDependOnTheOrder(string spt, int? build) =>
        Assert.Equal(build, SptBuilds.Pick(Version((1, "~5.0.0"), (2, "~4.1.6")), spt)?.Id);

    [Theory]
    [InlineData("4.1.7", 1)]
    [InlineData("4.0.13", 2)]
    [InlineData("3.11.4", 3)]
    [InlineData("5.0.0", null)]
    public void PicksFromMoreThanTwo(string spt, int? build) =>
        Assert.Equal(build, SptBuilds.Pick(Version((1, "~4.1"), (2, "~4.0.13"), (3, "~3.11")), spt)?.Id);

    [Fact]
    public void TakesTheNewestSptsFileWhenSeveralFit() =>
        Assert.Equal(2, SptBuilds.Pick(Version((1, "^4.0.0"), (2, "~4.1.0"), (3, ">=3.11.0")), "4.1.7")?.Id);

    [Fact]
    public void SkipsAFileItCannotRead() =>
        Assert.Equal(1, SptBuilds.Pick(Version((1, "~5.0.0"), (2, null), (3, "soon")), "5.0.0")?.Id);

    [Fact]
    public void SkipsAFileWithNoLink()
    {
        var version = Version((1, "~5.0.0"), (2, "~5.0.0"));
        version.Builds![1].Link = null;

        Assert.Equal(1, SptBuilds.Pick(version, "5.0.0")?.Id);
    }

    [Fact]
    public void LeavesASingleFileVersionAsItIs()
    {
        var single = Version((1, "~5.0.0"));
        var none = new ModVersion { Id = 1, Version = "1.0.0", Link = "https://example.test/a" };

        Assert.Same(single, SptBuilds.For(single, "5.0.0"));
        Assert.Same(none, SptBuilds.For(none, "5.0.0"));
    }

    private static List<ModVersionSummary> Published(params (string Version, string[] Constraints)[] versions) =>
    [
        .. versions.Select(v => new ModVersionSummary
        {
            Version = v.Version,
            SptVersionConstraint = string.Join(" || ", v.Constraints),
            Builds = [.. v.Constraints.Select((c, i) => new ModVersionBuild { Id = i + 1, Link = $"https://example.test/{i}", SptVersionConstraint = c })],
        }),
    ];

    [Theory]
    [InlineData("4.0.4", "4.1.7", true)]
    [InlineData("4.0.4.0", "4.1.7", true)]
    [InlineData("4.0.4", "5.0.0", true)]
    [InlineData("4.0.4", "4.1.2", false)]
    [InlineData("4.0.4", null, false)]
    [InlineData("4.0.3", "5.0.0", false)]
    [InlineData("9.9.9", "5.0.0", false)]
    [InlineData(null, "5.0.0", false)]
    public void SaysWhetherTheInstalledReleaseHasAFileForTheSpt(string? installed, string? spt, bool expected) =>
        Assert.Equal(expected, SptBuilds.HasFileFor(installed, Published(("4.0.4", ["5.0.0", "~4.1.3"]), ("4.0.3", ["5.0.0"])), spt));

    [Fact]
    public void SaysNoWithoutACatalogRelease() => Assert.False(SptBuilds.HasFileFor("1.0.0", null, "5.0.0"));

    [Fact]
    public async Task TheCatalogKeepsBuildsOnlyForSeveralFiles()
    {
        const string mods = """
            {"success":true,"data":[{"id":2930,"name":"ECOTI","versions":[
            {"id":18418,"version":"4.0.4","spt_version_constraint":"5.0.0 || ~4.1.3","builds":[
            {"id":33738,"link":"https://example.test/33738","spt_version_constraint":"5.0.0"},
            {"id":33739,"link":"https://example.test/33739","spt_version_constraint":"~4.1.3"}]},
            {"id":18153,"version":"4.0.3","spt_version_constraint":"5.0.0","builds":[
            {"id":33403,"link":"https://example.test/33403","spt_version_constraint":"5.0.0"}]}]}],
            "links":{},"meta":{"current_page":1,"last_page":1,"per_page":50,"total":1}}
            """;
        using var client = new SpModApiClient(new HttpClient(new FakeHttpMessageHandler(HttpStatusCode.OK, mods)));

        var versions = (await new ModCacheService(client).FetchAllAsync()).Listings.Single().Versions!;

        Assert.Equal([33738, 33739], versions[0].Builds!.Select(b => b.Id));
        Assert.Null(versions[1].Builds);
        Assert.True(SptBuilds.HasFileFor("4.0.4", versions, "4.1.7"));
    }
}
