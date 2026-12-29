using System.Net;
using System.Text.Json;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using TCFModManager.Core.SpModApi;
using Xunit;
using static TCFModManager.Core.Tests.PausingSpMod;

namespace TCFModManager.Core.Tests;

// OPEN-102 S3: Browse's dependency badges are asked for in batches, not one request for each card.
public class DependencyFlagLookupTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

    private static Mod Listing(int id, params string[] versions) => new()
    {
        Id = id,
        Name = $"Mod {id}",
        Versions = [.. versions.Select((v, i) => new ModVersionSummary { Id = id * 10 + i, Version = v })],
    };

    private static DependencyFlagLookup Lookup(PausingSpMod spMod, string? spt = "4.1.7") => new(spMod.Client, () => Task.FromResult(spt));

    private static string[] Pairs(string asked) => asked.Split("mods=")[1].Split('&')[0].Split(',');

    // Every third mod has a dependency.
    private static HttpResponseMessage Batch(HttpRequestMessage request, Func<string, bool>? answers = null)
    {
        var pairs = Pairs(Uri.UnescapeDataString(request.RequestUri!.PathAndQuery)).Where(p => answers?.Invoke(p) != false);
        return Json(JsonSerializer.Serialize(new
        {
            success = true,
            data = pairs.ToDictionary(p => p, p => int.Parse(p.Split(':')[0]) % 3 == 0 ? new object[] { new { id = 902, name = "BigBrain" } } : []),
        }));
    }

    // Every card asks before the gathering wait is over, as a page of them does.
    private static Task<bool?[]> AskAll(PausingSpMod spMod, IEnumerable<Mod> mods, DependencyFlagLookup? lookup = null)
    {
        lookup ??= Lookup(spMod);
        spMod.Clock.Running.Reset();
        var answers = mods.Select(lookup.AskAsync).ToList();
        spMod.Clock.Running.Set();
        return Task.WhenAll(answers).WaitAsync(Limit);
    }

    [Fact]
    public async Task AFullPageOfCardsIsThreeRequests()
    {
        var spMod = new PausingSpMod((request, _) => Batch(request));

        var answers = await AskAll(spMod, Enumerable.Range(1, 64).Select(i => Listing(i, "1.2.0", "1.1.0")));

        Assert.Equal(Enumerable.Range(1, 64).Select(i => (bool?)(i % 3 == 0)), answers);
        Assert.Equal([25, 25, 14], spMod.Asked.Select(a => Pairs(a).Length));
        Assert.All(spMod.Asked, a => Assert.Contains("spt_version=4.1.7", a));
        Assert.Equal("1:1.2.0", Pairs(spMod.Asked[0])[0]);
    }

    [Fact]
    public async Task EndlessScrollingStaysWellUnderWhatSpModAllows()
    {
        var spMod = new PausingSpMod((request, _) => Batch(request));

        await AskAll(spMod, Enumerable.Range(1, 1000).Select(i => Listing(i, "1.0.0")));

        Assert.Equal(40, spMod.Asked.Count);
        Assert.InRange(spMod.AskedAt.Max(from => spMod.AskedAt.Count(at => at >= from && at < from.AddSeconds(10))), 1, 28);
    }

    [Fact]
    public async Task TwoCardsForTheSameModAreAskedAboutOnce()
    {
        var spMod = new PausingSpMod((request, _) => Batch(request));

        Assert.Equal([true, true, false], await AskAll(spMod, [Listing(3, "1.0.0"), Listing(3, "1.0.0"), Listing(4, "1.0.0")]));

        Assert.Equal(["3:1.0.0", "4:1.0.0"], Pairs(Assert.Single(spMod.Asked)));
    }

    [Fact]
    public async Task ANewerReleaseIsAskedAboutBesideTheOneOnTheWay()
    {
        var spMod = new PausingSpMod((request, _) => Json("""{"success":true,"data":{"3:1.0.0":[],"3:1.1.0":[{"id":902,"name":"BigBrain"}]}}"""));

        Assert.Equal([false, true], await AskAll(spMod, [Listing(3, "1.0.0"), Listing(3, "1.1.0", "1.0.0")]));
    }

    [Fact]
    public async Task ACardThatComesAMomentLaterGoesInTheSameRequest()
    {
        var spMod = new PausingSpMod((request, _) => Batch(request));
        var lookup = Lookup(spMod);

        spMod.Clock.Running.Reset();
        var first = lookup.AskAsync(Listing(3, "1.0.0"));
        Assert.True(SpinWait.SpinUntil(() => spMod.Clock.HasWaited || spMod.Asked.Count > 0, Limit));
        var second = lookup.AskAsync(Listing(4, "1.0.0"));
        spMod.Clock.Running.Set();

        Assert.Equal([true, false], await Task.WhenAll(first, second).WaitAsync(Limit));
        Assert.Single(spMod.Asked);
    }

    [Fact]
    public async Task ItCarriesOnForCardsThatComeLater()
    {
        var spMod = new PausingSpMod((request, _) => Batch(request));
        var lookup = Lookup(spMod);

        Assert.True((await lookup.AskAsync(Listing(3, "1.0.0")).WaitAsync(Limit)));
        Assert.False((await lookup.AskAsync(Listing(4, "1.0.0")).WaitAsync(Limit)));

        Assert.Equal(2, spMod.Asked.Count);
    }

    // sp-mod leaves out a version it can't place, such as 1.0.0+310.
    [Fact]
    public async Task AModLeftOutOfTheAnswerIsAskedAboutAlone()
    {
        var spMod = new PausingSpMod((request, _) => request.RequestUri!.AbsolutePath.EndsWith("/dependencies")
            ? Batch(request, p => p != "6:1.0.0+310")
            : Json("""{"success":true,"data":[{"id":60,"version":"1.0.0+310","dependencies":[{"id":1}]}],"meta":{"last_page":1}}"""));

        Assert.Equal([true, true, false], await AskAll(spMod, [Listing(3, "1.0.0"), Listing(6, "1.0.0+310"), Listing(7, "1.0.0")]));

        Assert.Equal(2, spMod.Asked.Count);
        Assert.Contains("/mod/6/versions", spMod.Asked[1]);
        Assert.Contains("sort=-version", spMod.Asked[1]);
    }

    // A mod taken off sp-mod stays in the catalog until the next full read. Seen on 2026-12-29.
    [Fact]
    public async Task ARemovedModIsAskedAboutOnceAndTheOthersStillGetTheirs()
    {
        var spMod = new PausingSpMod((request, _) => request.RequestUri!.AbsolutePath switch
        {
            var path when path.EndsWith("/dependencies") => Batch(request, p => p == "3:1.0.0"),
            var path when path.Contains("/mod/5/") => new HttpResponseMessage(HttpStatusCode.NotFound)
            {
                Content = new StringContent("""{"success":false,"code":"NOT_FOUND","message":"Resource not found."}"""),
            },
            _ => Json("""{"success":true,"data":[{"id":60,"version":"1.0.0+310","dependencies":[{"id":1}]}],"meta":{"last_page":1}}"""),
        });
        var lookup = Lookup(spMod);

        Assert.Equal([null, true, true], await AskAll(spMod, [Listing(5, "1.0.0"), Listing(6, "1.0.0+310"), Listing(3, "1.0.0")], lookup));
        Assert.Equal(3, spMod.Asked.Count);

        Assert.Null(await lookup.AskAsync(Listing(5, "1.0.0")).WaitAsync(Limit));
        Assert.Equal(3, spMod.Asked.Count);

        await lookup.AskAsync(Listing(5, "1.1.0", "1.0.0")).WaitAsync(Limit);
        Assert.Equal(["5:1.1.0"], Pairs(spMod.Asked[3]));
    }

    // Any other refusal is asked about again the next time its card shows.
    [Fact]
    public async Task AModSpModFailsOnIsAskedAboutAgain()
    {
        var spMod = new PausingSpMod((request, i) => request.RequestUri!.AbsolutePath.EndsWith("/dependencies")
            ? Batch(request, _ => false)
            : i == 1 ? new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("") }
            : Json("""{"success":true,"data":[{"id":60,"version":"1.0.0","dependencies":[{"id":1}]}],"meta":{"last_page":1}}"""));
        var lookup = Lookup(spMod);

        Assert.Equal([null, true], await AskAll(spMod, [Listing(5, "1.0.0"), Listing(6, "1.0.0")], lookup));
        Assert.True(await lookup.AskAsync(Listing(5, "1.0.0")).WaitAsync(Limit));
    }

    [Fact]
    public async Task WithNoSptVersionToAskForEachIsAskedAboutAlone()
    {
        var spMod = new PausingSpMod(() => Json("""{"success":true,"data":[],"meta":{"last_page":1}}"""));

        Assert.Equal([false, false], await AskAll(spMod, [Listing(3, "1.0.0"), Listing(4, "1.0.0")], Lookup(spMod, spt: null)));

        Assert.All(spMod.Asked, a => Assert.Contains("/versions", a));
    }

    [Fact]
    public async Task AModWithNoReleaseHasNoneAndIsNotAskedAbout()
    {
        var spMod = new PausingSpMod((request, _) => Batch(request));

        Assert.False(await Lookup(spMod).AskAsync(Listing(3)).WaitAsync(Limit));

        Assert.Empty(spMod.Asked);
    }

    // A listing without its releases says nothing about whether it has any.
    [Fact]
    public async Task AModWithNoReleaseListIsAskedAboutAlone()
    {
        var spMod = new PausingSpMod((request, _) => request.RequestUri!.AbsolutePath.EndsWith("/dependencies")
            ? Batch(request)
            : Json("""{"success":true,"data":[{"id":60,"version":"1.0.0","dependencies":[{"id":1}]}],"meta":{"last_page":1}}"""));

        Assert.Equal([true, true], await AskAll(spMod, [new Mod { Id = 5, Name = "Mod 5" }, Listing(3, "1.0.0")]));

        Assert.Equal(["3:1.0.0"], Pairs(spMod.Asked[0]));
        Assert.Contains("/mod/5/versions", spMod.Asked[1]);
    }

    // The one request a Refresh press lets through during a pause is the press's own.
    [Fact]
    public async Task ABadgeDoesNotUseUpARefreshPress()
    {
        var spMod = new PausingSpMod((request, i) => i == 0 ? Blocked(3361) : Batch(request));
        var lookup = Lookup(spMod);
        await lookup.AskAsync(Listing(3, "1.0.0")).WaitAsync(Limit);

        var badge = await SpModTraffic.AskAnywayAsync(() => lookup.AskAsync(Listing(6, "1.0.0")).WaitAsync(Limit));

        Assert.Null(badge);
        Assert.Single(spMod.Asked);
    }

    [Fact]
    public async Task AskingAloneKeepsItsDistanceToo()
    {
        var spMod = new PausingSpMod(() => Json("""{"success":true,"data":[],"meta":{"last_page":1}}"""));

        await AskAll(spMod, Enumerable.Range(1, 60).Select(i => Listing(i, "1.0.0")), Lookup(spMod, spt: null));

        Assert.Equal(60, spMod.Asked.Count);
        Assert.InRange(spMod.AskedAt.Max(from => spMod.AskedAt.Count(at => at >= from && at < from.AddSeconds(10))), 1, 28);
    }

    [Fact]
    public async Task AShortPauseIsWaitedOutAndEveryCardGetsItsBadge()
    {
        var spMod = new PausingSpMod((request, i) => i == 1 ? Blocked(40) : Batch(request));

        var answers = await AskAll(spMod, Enumerable.Range(1, 64).Select(i => Listing(i, "1.0.0")));

        Assert.DoesNotContain(null, answers);
        Assert.Equal(4, spMod.Asked.Count);
        Assert.Equal([TimeSpan.FromSeconds(40)], spMod.Clock.Waits);
    }

    [Fact]
    public async Task ABlockLeavesTheRestUnansweredAfterOneRequest()
    {
        var spMod = new PausingSpMod((request, i) => i == 0 ? Blocked(3361) : Batch(request));
        var lookup = Lookup(spMod);

        Assert.All(await AskAll(spMod, Enumerable.Range(1, 200).Select(i => Listing(i, "1.0.0")), lookup), Assert.Null);
        Assert.Single(spMod.Asked);
        Assert.Empty(spMod.Clock.Waits);

        spMod.Clock.Now += TimeSpan.FromHours(1);
        Assert.True(await lookup.AskAsync(Listing(3, "1.0.0")).WaitAsync(Limit));
    }

    [Theory]
    [InlineData("4.1.7")]
    [InlineData(null)]
    public async Task ShortPausesThatKeepComingEndItForEveryCard(string? spt)
    {
        var spMod = new PausingSpMod(() => Blocked(10));

        Assert.All(await AskAll(spMod, Enumerable.Range(1, 200).Select(i => Listing(i, "1.0.0")), Lookup(spMod, spt)), Assert.Null);

        Assert.All(spMod.Asked, a => Assert.Equal(spMod.Asked[0], a));
    }

    [Fact]
    public async Task ABatchThatFailsLeavesItsOwnCardsUnansweredAndTheNextGoesOn()
    {
        var spMod = new PausingSpMod((request, i) => i == 0 ? new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("") } : Batch(request));

        var answers = await AskAll(spMod, Enumerable.Range(1, 30).Select(i => Listing(i, "1.0.0")));

        Assert.All(answers.Take(25), Assert.Null);
        Assert.DoesNotContain(null, answers.Skip(25));
    }

    // ---- how long an answer holds ----

    // sp-mod's list can show a release hours late: an answer about the one before it mustn't pass for its own.
    [Fact]
    public void AnAnswerHoldsUntilTheListingChanges()
    {
        var updated = DateTimeOffset.UtcNow.AddHours(-3);
        var asked = Listing(3, "1.0.0");
        asked.UpdatedAt = updated;
        var entry = DependencyFlagStore.Entry.For(asked, true);

        Assert.True(entry.HasDependencies);
        Assert.True(entry.HoldsFor(asked));

        var later = Listing(3, "1.1.0", "1.0.0");
        later.UpdatedAt = updated.AddHours(1);
        Assert.False(entry.HoldsFor(later));
        Assert.True(DependencyFlagStore.Entry.For(later, false).HoldsFor(asked));
        Assert.True(entry.HoldsFor(Listing(3, "1.0.0")));
    }

    // ---- which SPT version to ask for ----

    [Theory]
    [InlineData("4.1.7", "4.1.7")]
    [InlineData("4.1.99", "5.0.1")]
    [InlineData(null, "5.0.1")]
    public void ItAsksForAnSptVersionSpModHasPublished(string? installed, string expected) =>
        Assert.Equal(expected, DependencyFlagLookup.PublishedSpt(installed, [Release("4.1.7"), Release("5.0.1"), Release("5.0.0")]));

    [Fact]
    public void WithNoReleaseListItAsksForTheInstalledOne()
    {
        Assert.Equal("4.1.7", DependencyFlagLookup.PublishedSpt("4.1.7", []));
        Assert.Null(DependencyFlagLookup.PublishedSpt(null, []));
    }

    private static SptRelease Release(string version) => new(Version.Parse(version), version);
}
