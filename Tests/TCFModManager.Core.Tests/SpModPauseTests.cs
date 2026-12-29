using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using TCFModManager.Core.SpModApi;
using Xunit;
using static TCFModManager.Core.Tests.PausingSpMod;

namespace TCFModManager.Core.Tests;

// OPEN-102 S0: what the app does when Cloudflare blocks the connection from sp-mod's API for an hour.
public class SpModPauseTests
{
    private const string Pong = """{"success":true,"data":{"message":"pong"}}""";

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

    private static Task<bool> Retrying(PausingSpMod spMod) =>
        SpModRateLimit.RetryingAsync(() => spMod.Client.PingAsync(), "Test", CancellationToken.None, clock: spMod.Clock).WaitAsync(Limit);

    // ---- a long wait isn't waited out (Q9) ----

    [Fact]
    public async Task AnHourIsNotWaitedOutAndSaysWhenItEnds()
    {
        var spMod = new PausingSpMod(() => Blocked(3361));
        var ends = spMod.Clock.Now + TimeSpan.FromSeconds(3361);

        var refused = await Assert.ThrowsAsync<SpModApiRateLimitedException>(() => Retrying(spMod));

        Assert.Single(spMod.Asked);
        Assert.Empty(spMod.Clock.Waits);
        Assert.Equal(ends, refused.Until);
        Assert.Equal(ends, spMod.Client.Traffic.PausedUntil);
        Assert.Null(SpModRateLimit.WaitFor(refused));
    }

    [Theory]
    [InlineData(90, true)]
    [InlineData(91, false)]
    public async Task NinetySecondsIsTheMostItWaitsOut(int seconds, bool waits)
    {
        var spMod = new PausingSpMod(() => Blocked(seconds), () => Json(Pong));

        if (waits) Assert.True(await Retrying(spMod));
        else await Assert.ThrowsAsync<SpModApiRateLimitedException>(() => Retrying(spMod));

        Assert.Equal(waits ? 2 : 1, spMod.Asked.Count);
    }

    [Theory]
    [InlineData("mods")]
    [InlineData("addons")]
    [InlineData("version")]
    public async Task ABlockStopsAReadAfterOneRequest(string what)
    {
        var spMod = new PausingSpMod(() => Blocked(3361));

        await Assert.ThrowsAsync<SpModApiRateLimitedException>(() => (what switch
        {
            "mods" => (Task)new ModCacheService(spMod.Client).FetchAllAsync(),
            "addons" => new AddonCacheService(spMod.Client).FetchAllAsync(),
            _ => spMod.Client.FindModVersionAsync("791", "4.5.1"),
        }).WaitAsync(Limit));

        Assert.Single(spMod.Asked);
        Assert.Empty(spMod.Clock.Waits);
    }

    private sealed class Noted : IProgress<TimeSpan>
    {
        public List<TimeSpan> Waits { get; } = [];

        public void Report(TimeSpan value) => Waits.Add(value);
    }

    private static readonly RememberedDownload Brought = new()
    {
        Target = InstallTarget.For(new Mod { Id = 791, Name = "Acid's Bot Placement System" }),
        VersionLabel = "4.5.1",
        InstallPath = "unused",
    };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LookingUpADownloadsVersionSaysWhenItWaits(bool broughtBack)
    {
        var spMod = new PausingSpMod(
            () => Blocked(40),
            () => Json("""{"success":true,"data":[{"id":9,"version":"4.5.1","link":"https://example.test/9"}]}"""));
        var noted = new Noted();

        var version = await (broughtBack
            ? RememberedVersions.ResolveAsync(spMod.Client, Brought, waiting: noted)
            : spMod.Client.FindModVersionAsync("791", "4.5.1", waiting: noted)).WaitAsync(Limit);

        Assert.Equal(9, version?.Id);
        Assert.Equal([TimeSpan.FromSeconds(40)], noted.Waits);
    }

    // ---- one pause for the whole app (Q10) ----

    [Fact]
    public async Task NothingIsSentUntilThePauseEnds()
    {
        var spMod = new PausingSpMod(() => Blocked(3361), () => Json(Pong));
        var ends = spMod.Clock.Now + TimeSpan.FromSeconds(3361);
        await Assert.ThrowsAsync<SpModApiRateLimitedException>(() => spMod.Client.PingAsync());

        spMod.Clock.Now += TimeSpan.FromMinutes(30);
        var unsent = await Assert.ThrowsAsync<SpModApiRateLimitedException>(() => spMod.Client.PingAsync());
        await Assert.ThrowsAsync<SpModApiRateLimitedException>(() => SpModTraffic.BackgroundAsync(() => spMod.Client.PingAsync()));

        Assert.Single(spMod.Asked);
        Assert.True(unsent.NotSent);
        Assert.Equal(ends, unsent.Until);
        Assert.Equal(TimeSpan.FromSeconds(1561), unsent.RetryAfter);

        spMod.Clock.Now = ends;
        Assert.Null(spMod.Client.Traffic.PausedUntil);
        Assert.True(await spMod.Client.PingAsync());
        Assert.Equal(2, spMod.Asked.Count);
    }

    [Fact]
    public async Task AShortPauseHoldsTheOthersBackTooAndTheyCarryOn()
    {
        var spMod = new PausingSpMod(() => Blocked(40), () => Json(Pong));
        await Assert.ThrowsAsync<SpModApiRateLimitedException>(() => spMod.Client.PingAsync());
        spMod.Clock.Now += TimeSpan.FromSeconds(10);

        Assert.True(await Retrying(spMod));

        Assert.Equal([TimeSpan.FromSeconds(30)], spMod.Clock.Waits);
        Assert.Equal(2, spMod.Asked.Count);
    }

    [Fact]
    public async Task ABackgroundLookupThatIsRefusedPausesEverything()
    {
        var spMod = new PausingSpMod(() => Blocked(3600));

        await Assert.ThrowsAsync<SpModApiRateLimitedException>(() => SpModTraffic.BackgroundAsync(() => spMod.Client.PingAsync()));

        Assert.NotNull(spMod.Client.Traffic.PausedUntil);
        Assert.Equal(TimeSpan.FromHours(-1), spMod.Client.Traffic.QuietFor);
    }

    [Fact]
    public async Task ARefusalThatDoesNotSayHowLongDoesNotCutAPauseShort()
    {
        var spMod = new PausingSpMod(() => Blocked(null));
        var hour = new TaskCompletionSource();
        var late = spMod.Client.Traffic.TrackAsync<bool>(async () =>
        {
            await hour.Task;
            throw new SpModApiRateLimitedException(null, "HTTP 429", TimeSpan.FromHours(1)) { Until = spMod.Clock.Now + TimeSpan.FromHours(1) };
        });
        var quick = spMod.Client.Traffic.TrackAsync<bool>(async () =>
        {
            await late.ContinueWith(_ => { });
            throw new SpModApiRateLimitedException(null, "HTTP 429", null) { Until = spMod.Clock.Now + TimeSpan.FromSeconds(20) };
        });
        var ends = spMod.Clock.Now + TimeSpan.FromHours(1);

        hour.SetResult();
        await Assert.ThrowsAsync<SpModApiRateLimitedException>(() => quick);

        Assert.Equal(ends, spMod.Client.Traffic.PausedUntil);
    }

    // ---- a press of Refresh or Check for updates still asks, once ----

    [Fact]
    public async Task APressAsksOnceAndLeavesTheRestUnsent()
    {
        var spMod = new PausingSpMod(() => Blocked(3361), () => Blocked(3000));
        await Assert.ThrowsAsync<SpModApiRateLimitedException>(() => spMod.Client.PingAsync());

        await SpModTraffic.AskAnywayAsync(async () =>
        {
            for (var i = 0; i < 5; i++) await Assert.ThrowsAsync<SpModApiRateLimitedException>(() => spMod.Client.PingAsync());
            return true;
        });

        Assert.Equal(2, spMod.Asked.Count);
        Assert.Equal(spMod.Clock.Now + TimeSpan.FromSeconds(3000), spMod.Client.Traffic.PausedUntil);
    }

    [Fact]
    public async Task PressingAgainAndAgainDuringAPauseAsksOnceAMinute()
    {
        var spMod = new PausingSpMod(() => Blocked(3361));
        Task Press() => Assert.ThrowsAsync<SpModApiRateLimitedException>(() => SpModTraffic.AskAnywayAsync(() => spMod.Client.PingAsync()));

        await Press();
        for (var i = 0; i < 10; i++) await Press();
        Assert.Equal(2, spMod.Asked.Count);

        spMod.Clock.Now += TimeSpan.FromMinutes(1);
        await Press();
        Assert.Equal(3, spMod.Asked.Count);
    }

    [Fact]
    public async Task APressThatIsAnsweredEndsThePauseForEverything()
    {
        var spMod = new PausingSpMod(() => Blocked(3361), () => Json(Pong));
        await Assert.ThrowsAsync<SpModApiRateLimitedException>(() => spMod.Client.PingAsync());

        Assert.True(await SpModTraffic.AskAnywayAsync(async () => await spMod.Client.PingAsync() && await spMod.Client.PingAsync()));

        Assert.Null(spMod.Client.Traffic.PausedUntil);
        Assert.True(await spMod.Client.PingAsync());
        Assert.Equal(4, spMod.Asked.Count);
    }

    [Fact]
    public async Task APressDoesNotLetAnythingElseThrough()
    {
        var spMod = new PausingSpMod(() => Blocked(3361));
        await Assert.ThrowsAsync<SpModApiRateLimitedException>(() => spMod.Client.PingAsync());

        var pressed = new TaskCompletionSource();
        var press = SpModTraffic.AskAnywayAsync(async () =>
        {
            await pressed.Task;
            return true;
        });

        await Assert.ThrowsAsync<SpModApiRateLimitedException>(() => spMod.Client.PingAsync());
        pressed.SetResult();
        await press;

        Assert.Single(spMod.Asked);
    }

    [Fact]
    public async Task WhatAPressLeavesRunningKeepsToALaterPause()
    {
        var spMod = new PausingSpMod(() => Blocked(3361));
        var later = new TaskCompletionSource();
        Task<bool>? left = null;

        async Task<bool> LeftRunning()
        {
            await later.Task;
            return await spMod.Client.PingAsync();
        }

        await SpModTraffic.AskAnywayAsync(() => Task.FromResult(left = LeftRunning()));
        await Assert.ThrowsAsync<SpModApiRateLimitedException>(() => spMod.Client.PingAsync());
        later.SetResult();

        await Assert.ThrowsAsync<SpModApiRateLimitedException>(() => left!);
        Assert.Single(spMod.Asked);
    }

    [Fact]
    public async Task AnAnswerToSomethingAskedBeforeThePauseDoesNotEndIt()
    {
        var spMod = new PausingSpMod(() => Blocked(3361));
        var answered = new TaskCompletionSource<bool>();
        var early = spMod.Client.Traffic.TrackAsync(() => answered.Task);

        await Assert.ThrowsAsync<SpModApiRateLimitedException>(() => spMod.Client.PingAsync());
        answered.SetResult(true);

        Assert.True(await early);
        Assert.NotNull(spMod.Client.Traffic.PausedUntil);
    }

    // ---- what a refusal says (Q9, F7) ----

    [Fact]
    public async Task ABrokenRetryAfterCannotShutTheAppOutForGood()
    {
        var spMod = new PausingSpMod(() => Blocked(int.MaxValue));

        var refused = await Assert.ThrowsAsync<SpModApiRateLimitedException>(() => spMod.Client.PingAsync());

        Assert.Equal(spMod.Clock.Now + TimeSpan.FromDays(1), refused.Until);
    }

    [Fact]
    public async Task ARetryAfterDateIsCountedOnSpModsClockNotThisPcs()
    {
        PausingSpMod spMod = null!;
        spMod = new PausingSpMod(() =>
        {
            var answer = Blocked(null);
            answer.Headers.Date = spMod.Clock.Now.AddHours(-3);
            answer.Headers.RetryAfter = new(answer.Headers.Date.Value.AddMinutes(30));
            return answer;
        });

        var refused = await Assert.ThrowsAsync<SpModApiRateLimitedException>(() => spMod.Client.PingAsync());

        Assert.Equal(TimeSpan.FromMinutes(30), refused.RetryAfter);
        Assert.Equal(spMod.Clock.Now.AddMinutes(30), refused.Until);
    }

    [Fact]
    public void TheLogLineHasWhatSpModAndCloudflareSaid()
    {
        var answer = Blocked(3361);
        answer.Headers.TryAddWithoutValidation("CF-RAY", "a7148f758c9d0b56-AMS");

        Assert.Equal(
            "429 for /api/v0/mods: Retry-After 3361, cf-cache-status none, Age none, CF-RAY a7148f758c9d0b56-AMS",
            SpModRateLimit.LogLine("/api/v0/mods", answer));

        var cached = Blocked(null);
        cached.Headers.TryAddWithoutValidation("cf-cache-status", "HIT");
        cached.Headers.TryAddWithoutValidation("Age", "12");

        Assert.Equal(
            "429 for /api/v0/mods: Retry-After none, cf-cache-status HIT, Age 12, CF-RAY none",
            SpModRateLimit.LogLine("/api/v0/mods", cached));
    }
}
