using System.Net;
using System.Text;
using TCFModManager.Core.Services;
using TCFModManager.Core.SpModApi;
using Xunit;
using static TCFModManager.Core.Tests.PausingSpMod;

namespace TCFModManager.Core.Tests;

// OPEN-107 Q1 and Q3: no 60 seconds hold more requests than the app allows itself, and the catalogs are read every two hours.
public class SpModPaceTests
{
    private const string Pong = """{"success":true,"data":{"message":"pong"}}""";

    // What sp-mod published on 2027-01-01 (OPEN-107 Q15).
    [Fact]
    public void TheAppsOwnLimitsStayUnderSpMods()
    {
        Assert.InRange(SpModMinute.Waits, SpModMinute.AutomaticWaits + 1, 50 * 8 / 10);
        Assert.InRange(SpModBudget.AsksFrom, SpModBudget.AutomaticStops + 1, SpModBudget.Stops - 1);
        Assert.Equal(1500, SpModBudget.Stops + SpModBudget.Overflow);
        Assert.InRange(SpModWebMinute.Waits, 1, 10 * 8 / 10);
    }

    private static int BusiestMinute(PausingSpMod spMod) =>
        spMod.AskedAt.Max(from => spMod.AskedAt.Count(at => at >= from && at - from < TimeSpan.FromSeconds(60)));

    private static async Task Ping(PausingSpMod spMod, int times)
    {
        for (var i = 0; i < times; i++) await spMod.Client.PingAsync();
    }

    [Theory]
    [InlineData(true, SpModMinute.AutomaticWaits)]
    [InlineData(false, SpModMinute.Waits)]
    public async Task ABurstIsSpreadOutAndAllOfItGoesOut(bool automatic, int most)
    {
        var spMod = new PausingSpMod(() => Json(Pong));
        var start = spMod.Clock.Now;

        await (automatic ? SpModTraffic.AutomaticAsync(() => Ping(spMod, 200)) : Ping(spMod, 200));

        Assert.Equal(200, spMod.Asked.Count);
        Assert.Equal(most, BusiestMinute(spMod));
        Assert.Equal(start.AddMinutes((200 - 1) / most), spMod.Clock.Now);
    }

    [Fact]
    public async Task APressStillHasRoomWhenAutomaticOnesWait()
    {
        var spMod = new PausingSpMod(() => Json(Pong));
        await SpModTraffic.AutomaticAsync(() => Ping(spMod, SpModMinute.AutomaticWaits));

        await Ping(spMod, SpModMinute.Waits - SpModMinute.AutomaticWaits);
        Assert.Empty(spMod.Clock.Waits);

        await SpModTraffic.AutomaticAsync(() => Ping(spMod, 1));
        Assert.Equal([TimeSpan.FromSeconds(60)], spMod.Clock.Waits);
    }

    [Fact]
    public async Task APlaceIsFreeAMinuteAfterItWasTaken()
    {
        var spMod = new PausingSpMod(() => Json(Pong));
        await Ping(spMod, 1);
        spMod.Clock.Now += TimeSpan.FromSeconds(20);
        await Ping(spMod, SpModMinute.Waits - 1);

        await Ping(spMod, 2);

        Assert.Equal([TimeSpan.FromSeconds(40), TimeSpan.FromSeconds(20)], spMod.Clock.Waits);
    }

    [Fact]
    public async Task AnAutomaticOneWaitsOnceForAllThePressesItIsBehind()
    {
        var spMod = new PausingSpMod(() => Json(Pong));
        await Ping(spMod, SpModMinute.Waits - SpModMinute.AutomaticWaits);
        spMod.Clock.Now += TimeSpan.FromSeconds(20);
        await Ping(spMod, SpModMinute.AutomaticWaits);

        await SpModTraffic.AutomaticAsync(() => Ping(spMod, 1));

        Assert.Equal([TimeSpan.FromSeconds(60)], spMod.Clock.Waits);
    }

    // ---- other copies on the connection ----

    private static SpModUsage Sent(SpModUsage usage, int times)
    {
        for (var i = 0; i < times; i++) usage.Sent();
        usage.Save();
        return usage;
    }

    private static Task<int> Ask(SpModTraffic traffic) => traffic.TrackAsync(() => Task.FromResult(0));

    [Fact]
    public async Task ASecondCopyOnThisPcTakesPlacesToo()
    {
        var folder = Directory.CreateTempSubdirectory("tcfmm-minute-");
        try
        {
            var clock = new SkippingClock();
            var traffic = new SpModTraffic(clock, new SpModUsage(folder.FullName, "here", clock));
            var beside = Sent(new SpModUsage(folder.FullName, "beside", clock), SpModMinute.AutomaticWaits);

            Assert.Equal((0, SpModMinute.AutomaticWaits), (traffic.SentThisMinute, traffic.CountedThisMinute));
            for (var i = SpModMinute.AutomaticWaits; i < SpModMinute.Waits; i++) await Ask(traffic);
            Assert.Empty(clock.Waits);
            Assert.Equal(SpModMinute.Waits, traffic.CountedThisMinute);

            await Ask(traffic);
            Assert.InRange(Assert.Single(clock.Waits), TimeSpan.FromSeconds(55), TimeSpan.FromSeconds(65));

            clock.Now += TimeSpan.FromMinutes(2);
            Sent(beside, SpModMinute.AutomaticWaits);
            await SpModTraffic.AutomaticAsync(() => Ask(traffic));
            Assert.Equal(2, clock.Waits.Count);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task APcOnTheNetworkTakesPlacesWhileSharingIsOn()
    {
        var clock = new SkippingClock();
        var here = new SpModUsage(clock: clock);
        var traffic = new SpModTraffic(clock, here);
        var there = Sent(new SpModUsage(clock: clock), SpModMinute.Waits);
        here.Heard(Encoding.UTF8.GetBytes(there.ToMessage()));
        here.Heard(Encoding.UTF8.GetBytes(there.ToMessage()));

        await Ask(traffic);
        Assert.Empty(clock.Waits);

        here.CountsNetwork = true;
        Assert.Equal((1, SpModMinute.Waits + 1), (traffic.SentThisMinute, traffic.CountedThisMinute));
        await Ask(traffic);
        Assert.Single(clock.Waits);
    }

    [Theory]
    [InlineData(-30)]
    [InlineData(30)]
    public void APcWhoseClockIsOffStillCountsAndNeverForLongerThanAMinute(int secondsAhead)
    {
        var clock = new SkippingClock();
        var here = new SpModUsage(clock: clock) { CountsNetwork = true };
        var there = Sent(new SpModUsage(clock: new SkippingClock { Now = clock.Now.AddSeconds(secondsAhead) }), 7);
        here.Heard(Encoding.UTF8.GetBytes(there.ToMessage()));

        var (leavesAt, count) = Assert.Single(here.OthersLastMinute());

        Assert.Equal(7, count);
        Assert.InRange(leavesAt, clock.Now, clock.Now.AddSeconds(65));
    }

    [Fact]
    public async Task ItWaitsUntilEnoughOfTheOthersPlacesAreFree()
    {
        var clock = new SkippingClock();
        var here = new SpModUsage(clock: clock) { CountsNetwork = true };
        var traffic = new SpModTraffic(clock, here);
        var there = Sent(new SpModUsage(clock: clock), 10);
        clock.Now += TimeSpan.FromSeconds(20);
        Sent(there, SpModMinute.Waits);
        here.Heard(Encoding.UTF8.GetBytes(there.ToMessage()));

        await Ask(traffic);

        Assert.InRange(Assert.Single(clock.Waits), TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(65));
    }

    [Fact]
    public async Task RequestsAskedTogetherCannotShareAPlace()
    {
        var clock = new StoppedClock();
        var traffic = new SpModTraffic(clock);
        var sent = 0;

        var all = Enumerable.Range(0, 300).Select(_ => Task.Run(() =>
        {
            var waiting = traffic.TrackAsync(() => Task.FromResult(Interlocked.Increment(ref sent)));
        }));
        await Task.WhenAll(all);

        Assert.Equal((SpModMinute.Waits, 300 - SpModMinute.Waits), (sent, clock.Waiting));
    }

    // Time stands still, and a wait never ends.
    private sealed class StoppedClock : TimeProvider
    {
        private int _waiting;

        public int Waiting => _waiting;

        public override DateTimeOffset GetUtcNow() => new(2026, 12, 29, 18, 0, 0, TimeSpan.Zero);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Interlocked.Increment(ref _waiting);
            return new Never();
        }

        private sealed class Never : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose() { }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task OneThatWasWaitingKeepsToAPauseAskedForMeanwhile()
    {
        var spMod = new PausingSpMod((_, i) => i < SpModMinute.Waits - 1 ? Json(Pong) : Blocked(3600));
        await Ping(spMod, SpModMinute.Waits - 1);
        await Assert.ThrowsAsync<SpModApiRateLimitedException>(() => Ping(spMod, 1));

        var unsent = await Assert.ThrowsAsync<SpModApiRateLimitedException>(() => Ping(spMod, 1));

        Assert.True(unsent.NotSent);
        Assert.Empty(spMod.Clock.Waits);
        Assert.Equal(SpModMinute.Waits, spMod.Asked.Count);
    }

    [Fact]
    public async Task APauseThatComesDuringTheWaitStopsIt()
    {
        var clock = new SkippingClock();
        var traffic = new SpModTraffic(clock);
        for (var i = 0; i < SpModMinute.Waits; i++) await traffic.TrackAsync(() => Task.FromResult(0));

        clock.Running.Reset();
        var sent = false;
        var waiting = traffic.TrackAsync(() => Task.FromResult(sent = true));
        Assert.False(waiting.IsCompleted);

        await Assert.ThrowsAsync<SpModApiRateLimitedException>(() => traffic.TrackAsync<int>(() =>
            throw new SpModApiRateLimitedException(null, "", TimeSpan.FromHours(1)) { Until = clock.Now.AddHours(1) }));
        clock.Running.Set();

        Assert.True((await Assert.ThrowsAsync<SpModApiRateLimitedException>(() => waiting)).NotSent);
        Assert.False(sent);
    }

    [Fact]
    public async Task AWaitCanBeCancelled()
    {
        var clock = new SkippingClock();
        var traffic = new SpModTraffic(clock);
        for (var i = 0; i < SpModMinute.Waits; i++) await traffic.TrackAsync(() => Task.FromResult(0));

        clock.Running.Reset();
        using var cancel = new CancellationTokenSource();
        var waiting = traffic.TrackAsync(() => Task.FromResult(0), cancel.Token);
        cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        clock.Running.Set();
    }

    [Fact]
    public async Task ThePingAfterARefusalTakesAPlaceToo()
    {
        var spMod = new PausingSpMod((request, _) => request.RequestUri!.AbsolutePath.EndsWith("/mods", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("") }
            : Json(Pong));
        await Assert.ThrowsAsync<SpModApiException>(() => spMod.Client.GetModsAsync());

        await Ping(spMod, SpModMinute.Waits - 2);
        Assert.Empty(spMod.Clock.Waits);
        await Ping(spMod, 1);

        Assert.Single(spMod.Clock.Waits);
    }

    [Fact]
    public async Task TheMinutesCountDropsByItself()
    {
        var spMod = new PausingSpMod(() => Json(Pong));
        await Ping(spMod, 3);
        spMod.Clock.Now += TimeSpan.FromSeconds(30);
        await Ping(spMod, 2);
        Assert.Equal(5, spMod.Client.Traffic.SentThisMinute);

        spMod.Clock.Now += TimeSpan.FromSeconds(30);
        Assert.Equal(2, spMod.Client.Traffic.SentThisMinute);
        spMod.Clock.Now += TimeSpan.FromSeconds(30);
        Assert.Equal(0, spMod.Client.Traffic.SentThisMinute);
    }

    [Fact]
    public async Task AClockPutBackDoesNotHoldRequestsUp()
    {
        var spMod = new PausingSpMod(() => Json(Pong));
        await Ping(spMod, SpModMinute.Waits);

        spMod.Clock.Now -= TimeSpan.FromHours(5);
        await Ping(spMod, 1);

        Assert.Empty(spMod.Clock.Waits);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(119, false)]
    [InlineData(120, true)]
    [InlineData(-1, true)]
    public void ACatalogIsReadAgainAfterTwoHours(int minutesOld, bool due)
    {
        var now = new DateTimeOffset(2026, 12, 29, 18, 0, 0, TimeSpan.Zero);

        Assert.Equal(due, CatalogSchedule.IsDue(now.AddMinutes(-minutesOld), now));
        Assert.True(CatalogSchedule.IsDue(null, now));
        Assert.True(CatalogSchedule.IsDue(default(DateTimeOffset), now));
    }
}
