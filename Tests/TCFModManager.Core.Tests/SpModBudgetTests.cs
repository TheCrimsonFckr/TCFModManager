using System.Net;
using System.Text;
using System.Text.Json;
using TCFModManager.Core.SpModApi;
using Xunit;
using static TCFModManager.Core.Tests.PausingSpMod;

namespace TCFModManager.Core.Tests;

// OPEN-102 S5: a day's requests are counted and held back at the app's limits, and a refused connection stops asking.
public sealed class SpModBudgetTests : IDisposable
{
    private const string Pong = """{"success":true,"data":{"message":"pong"}}""";

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("tcfmm-usage-");

    public void Dispose() => _folder.Delete(recursive: true);

    private static HttpResponseMessage Forbidden() =>
        new(HttpStatusCode.Forbidden) { Content = new StringContent("error code: 1020") };

    private static void Send(PausingSpMod spMod, int count)
    {
        for (var i = 0; i < count; i++) spMod.Client.Traffic.Usage.Sent();
    }

    private static Task<SpModApiRateLimitedException> Refused(Func<Task> ask) => Assert.ThrowsAsync<SpModApiRateLimitedException>(ask);

    // ---- the limits ----

    [Fact]
    public async Task AutomaticRequestsStopFirstAndAPressStillGoesOut()
    {
        var spMod = new PausingSpMod(() => Json(Pong));
        Send(spMod, SpModBudget.AutomaticStops - 1);

        Assert.True(await SpModTraffic.AutomaticAsync(() => spMod.Client.PingAsync()));
        var held = await Refused(() => SpModTraffic.AutomaticAsync(() => spMod.Client.PingAsync()));
        await Refused(() => SpModTraffic.BackgroundAsync(() => spMod.Client.PingAsync()));

        Assert.Equal(SpModHold.AutomaticLimit, held.Why);
        Assert.True(held.NotSent);
        Assert.Null(spMod.Client.Traffic.PausedUntil);
        Assert.Null(spMod.Client.Traffic.Held);
        Assert.True(await spMod.Client.PingAsync());
        Assert.Equal(2, spMod.Asked.Count);
    }

    [Fact]
    public async Task APressInsideAnAutomaticCheckIsStillAPress()
    {
        var spMod = new PausingSpMod(() => Json(Pong));
        Send(spMod, SpModBudget.AutomaticStops);

        Assert.True(await SpModTraffic.AutomaticAsync(() => SpModTraffic.AskAnywayAsync(() => spMod.Client.PingAsync())));
    }

    [Theory]
    [InlineData(true, 3)]
    [InlineData(false, 0)]
    public async Task GoingPastTheSecondLimitIsAskedOnceForEverythingWaiting(bool yes, int sent)
    {
        var spMod = new PausingSpMod(() => Json(Pong));
        Send(spMod, SpModBudget.AsksFrom);
        var answer = new TaskCompletionSource<bool>();
        var askedWith = new List<int>();
        spMod.Client.Traffic.AskToCarryOn = count =>
        {
            askedWith.Add(count);
            return answer.Task;
        };

        var all = Enumerable.Range(0, 3).Select(async _ =>
        {
            try
            {
                return await spMod.Client.PingAsync();
            }
            catch (SpModApiRateLimitedException ex) when (ex.Why == SpModHold.NotCarriedOn)
            {
                return false;
            }
        }).ToList();
        answer.SetResult(yes);
        await Task.WhenAll(all);

        Assert.Equal([SpModBudget.AsksFrom], askedWith);
        Assert.Equal(sent, spMod.Asked.Count);
    }

    [Fact]
    public async Task AYesStandsAndANoIsAskedAgainOnTheNextPress()
    {
        var spMod = new PausingSpMod(() => Json(Pong));
        Send(spMod, SpModBudget.AsksFrom);
        var answers = new Queue<bool>([false, true]);
        spMod.Client.Traffic.AskToCarryOn = _ => Task.FromResult(answers.Dequeue());

        await Refused(() => spMod.Client.PingAsync());
        await Refused(() => spMod.Client.PingAsync());
        Assert.Single(answers);

        spMod.Clock.Now += TimeSpan.FromSeconds(30);
        Assert.True(await spMod.Client.PingAsync());
        Assert.True(await spMod.Client.PingAsync());
        Assert.Empty(answers);
    }

    [Fact]
    public async Task ItAsksAgainOnceTheCountHasDroppedAndRisen()
    {
        var spMod = new PausingSpMod(() => Json(Pong));
        Send(spMod, SpModBudget.AsksFrom);
        var asked = 0;
        spMod.Client.Traffic.AskToCarryOn = _ => Task.FromResult(++asked > 0);
        await spMod.Client.PingAsync();

        spMod.Clock.Now += TimeSpan.FromHours(26);
        await spMod.Client.PingAsync();
        Send(spMod, SpModBudget.AsksFrom);
        await spMod.Client.PingAsync();

        Assert.Equal(2, asked);
    }

    [Fact]
    public async Task NothingGoesOutPastTheLastLimitAndItSaysUntilWhen()
    {
        var spMod = new PausingSpMod(() => Json(Pong));
        spMod.Clock.Now = new(2026, 12, 29, 9, 30, 0, TimeSpan.Zero);
        Send(spMod, 500);
        spMod.Clock.Now += TimeSpan.FromHours(3);
        Send(spMod, SpModBudget.Stops - 500);
        spMod.Client.Traffic.AskToCarryOn = _ => Task.FromResult(true);

        var held = await Refused(() => SpModTraffic.AskAnywayAsync(() => spMod.Client.PingAsync()));

        Assert.Equal(SpModHold.DayLimit, held.Why);
        Assert.Equal(new DateTimeOffset(2026, 12, 30, 10, 0, 0, TimeSpan.Zero), held.Until);
        Assert.Equal((SpModHold.DayLimit, held.Until!.Value), spMod.Client.Traffic.Held);
        Assert.Empty(spMod.Asked);

        spMod.Clock.Now = held.Until.Value;
        Assert.True(await spMod.Client.PingAsync());
    }

    [Fact]
    public async Task EveryRequestCountsRefusedOnesToo()
    {
        var spMod = new PausingSpMod(() => Json(Pong), () => Blocked(20));

        await spMod.Client.PingAsync();
        await Refused(() => spMod.Client.PingAsync());
        await Refused(() => spMod.Client.PingAsync());

        Assert.Equal(2, spMod.Client.Traffic.Usage.Total);
    }

    // ---- a refused connection ----

    [Fact]
    public async Task AConnectionRefusedAltogetherStopsForADay()
    {
        var spMod = new PausingSpMod(Forbidden);
        var ends = spMod.Clock.Now.AddHours(24);

        var refused = await Refused(() => spMod.Client.GetModsAsync());
        var held = await Refused(() => spMod.Client.GetAddonsAsync());

        Assert.Equal(["/api/v0/mods", "/api/v0/ping"], spMod.Asked);
        Assert.Equal((SpModHold.Refused, ends), (refused.Why, refused.Until));
        Assert.False(refused.NotSent);
        Assert.Equal((SpModHold.Refused, true), (held.Why, held.NotSent));
        Assert.Equal((SpModHold.Refused, ends), spMod.Client.Traffic.Held);
    }

    [Fact]
    public async Task OneAddressRefusedIsAnErrorForThatOneOnly()
    {
        var spMod = new PausingSpMod((request, _) => request.RequestUri!.AbsolutePath.EndsWith("/mods", StringComparison.Ordinal) ? Forbidden() : Json(Pong));

        for (var i = 0; i < 3; i++)
            Assert.Equal(HttpStatusCode.Forbidden, (await Assert.ThrowsAsync<SpModApiException>(() => spMod.Client.GetModsAsync())).StatusCode);

        Assert.Single(spMod.Asked, "/api/v0/ping");
        Assert.Null(spMod.Client.Traffic.PausedUntil);

        spMod.Clock.Now += TimeSpan.FromMinutes(10);
        await Assert.ThrowsAsync<SpModApiException>(() => spMod.Client.GetModsAsync());
        Assert.Equal(2, spMod.Asked.Count(a => a == "/api/v0/ping"));
    }

    [Fact]
    public async Task APressGetsThroughARefusalOnceAnHourAndAnAnswerEndsIt()
    {
        var open = false;
        var spMod = new PausingSpMod((_, _) => open ? Json(Pong) : Forbidden());
        Task<bool> Press() => SpModTraffic.AskAnywayAsync(() => spMod.Client.PingAsync());

        await Refused(() => spMod.Client.PingAsync());
        await Refused(Press);
        spMod.Clock.Now += TimeSpan.FromMinutes(59);
        await Refused(Press);
        Assert.Equal(2, spMod.Asked.Count);

        open = true;
        spMod.Clock.Now += TimeSpan.FromMinutes(1);
        Assert.True(await Press());
        Assert.Null(spMod.Client.Traffic.Held);
        Assert.True(await spMod.Client.PingAsync());
    }

    [Fact]
    public async Task ARefusalOutlastsARestart()
    {
        var clock = new SkippingClock();
        SpModTraffic Start() => new(clock, new SpModUsage(_folder.FullName, "here", clock));

        var first = Start();
        var spMod = new HttpClient(new Always(Forbidden));
        await Refused(() => new SpModApiClient(spMod, traffic: first).PingAsync());
        first.Usage.Save();

        Assert.Equal((SpModHold.Refused, clock.Now.AddHours(24)), Start().Held);

        clock.Now += TimeSpan.FromHours(24);
        Assert.Null(Start().Held);
    }

    private sealed class Always(Func<HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(answer());
    }

    // ---- the count ----

    [Fact]
    public void AnHourLeavesTheCountOnceAllOfItIsADayOld()
    {
        var clock = new SkippingClock { Now = new(2026, 12, 29, 9, 30, 0, TimeSpan.Zero) };
        var usage = new SpModUsage(clock: clock);
        usage.Sent();

        clock.Now = new(2026, 12, 30, 0, 0, 0, TimeSpan.Zero);
        Assert.Equal(1, usage.Total);
        clock.Now = new(2026, 12, 30, 9, 59, 59, TimeSpan.Zero);
        Assert.Equal(1, usage.Total);
        clock.Now = new(2026, 12, 30, 10, 0, 0, TimeSpan.Zero);
        Assert.Equal(0, usage.Total);
    }

    [Fact]
    public void TheLastHourGoesOverTheClocksHour()
    {
        var clock = new SkippingClock { Now = new(2026, 12, 29, 18, 50, 0, TimeSpan.Zero) };
        var usage = new SpModUsage(_folder.FullName, "here", clock);
        usage.Sent();
        clock.Now = new(2026, 12, 29, 19, 5, 0, TimeSpan.Zero);
        usage.Sent();
        usage.Save();
        Assert.Equal(2, usage.LastHour);
        Assert.Equal(2, new SpModUsage(_folder.FullName, "here", clock).LastHour);

        clock.Now = new(2026, 12, 29, 19, 50, 0, TimeSpan.Zero);
        Assert.Equal(2, usage.LastHour);
        clock.Now = new(2026, 12, 29, 19, 55, 0, TimeSpan.Zero);
        Assert.Equal(1, usage.LastHour);
        clock.Now = new(2026, 12, 29, 20, 10, 0, TimeSpan.Zero);
        Assert.Equal((0, 2), (usage.LastHour, usage.Total));
    }

    [Fact]
    public void TheLastHourIsEveryCopys()
    {
        var clock = new SkippingClock { Now = new(2026, 12, 29, 18, 59, 0, TimeSpan.Zero) };
        var here = new SpModUsage(_folder.FullName, "here", clock) { CountsNetwork = true };
        var beside = new SpModUsage(_folder.FullName, "beside", clock);
        var there = new SpModUsage(clock: clock);
        here.Sent();
        beside.Sent();
        beside.Sent();
        beside.Save();
        for (var i = 0; i < 4; i++) there.Sent();
        clock.Now = new(2026, 12, 29, 19, 4, 0, TimeSpan.Zero);
        Tell(here, there);
        Tell(here, there);

        Assert.Equal(7, here.LastHour);
        here.CountsNetwork = false;
        Assert.Equal(3, here.LastHour);
    }

    [Fact]
    public void ACopyThatDoesNotSayItsLastHourCountsForTheClocksHour()
    {
        var clock = new SkippingClock { Now = new(2026, 12, 29, 19, 30, 0, TimeSpan.Zero) };
        var hour = clock.Now.ToUnixTimeSeconds() / 3600;
        var here = new SpModUsage(clock: clock) { CountsNetwork = true };

        here.Heard(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            V = 1,
            Copies = new Dictionary<string, object> { ["older"] = new Dictionary<string, int> { [$"{hour - 1}"] = 50, [$"{hour}"] = 6 } },
        })));

        Assert.Equal((6, 56), (here.LastHour, here.Total));
    }

    [Fact]
    public void ItDropsBelowALimitWhenEnoughHoursHaveLeft()
    {
        var clock = new SkippingClock { Now = new(2026, 12, 29, 9, 30, 0, TimeSpan.Zero) };
        var usage = new SpModUsage(clock: clock);
        for (var hour = 0; hour < 3; hour++, clock.Now += TimeSpan.FromHours(1))
            for (var i = 0; i < 10; i++) usage.Sent();

        Assert.Equal(new(2026, 12, 30, 10, 0, 0, TimeSpan.Zero), usage.DropsBelow(21));
        Assert.Equal(new(2026, 12, 30, 11, 0, 0, TimeSpan.Zero), usage.DropsBelow(20));
        Assert.Equal(clock.Now, usage.DropsBelow(31));
    }

    [Fact]
    public void WhatWasSavedOrSaidADayAgoIsNotCounted()
    {
        var clock = new SkippingClock { Now = new(2026, 12, 28, 23, 59, 0, TimeSpan.Zero) };
        var there = new SpModUsage(clock: clock);
        there.Sent();
        var yesterday = there.ToMessage();
        var here = new SpModUsage(_folder.FullName, "here", clock) { CountsNetwork = true };
        here.Sent();
        here.Heard(Encoding.UTF8.GetBytes(yesterday));
        here.Save();
        Assert.Equal(2, here.Total);

        clock.Now += TimeSpan.FromHours(24) + TimeSpan.FromMinutes(1);
        var again = new SpModUsage(_folder.FullName, "here", clock) { CountsNetwork = true };
        again.Heard(Encoding.UTF8.GetBytes(yesterday));

        Assert.Equal((0, 0), (here.Total, again.Total));
    }

    [Fact]
    public void ARestartAndASecondCopyOnThisPcCountTogether()
    {
        var clock = new SkippingClock();
        var first = new SpModUsage(_folder.FullName, @"G:\SPT 4.1\data", clock);
        first.Sent();
        first.Sent();
        first.Save();

        var again = new SpModUsage(_folder.FullName, @"g:\spt 4.1\DATA", clock);
        Assert.Equal((first.Id, 2), (again.Id, again.Total));

        var second = new SpModUsage(_folder.FullName, @"G:\SPT 4.0\data", clock);
        second.Sent();
        second.Save();
        clock.Now += TimeSpan.FromSeconds(10);

        Assert.Equal((3, 3, 0), (second.Total, second.ThisPc, second.Network));
        Assert.Equal(3, again.Total);
        Assert.Equal(2, Directory.GetFiles(_folder.FullName, "*.json").Length);
    }

    [Fact]
    public void ADamagedFileIsNotCounted()
    {
        File.WriteAllText(Path.Combine(_folder.FullName, "other.json"), "{ not json");

        Assert.Equal(0, new SpModUsage(_folder.FullName, "here").Total);
    }

    // ---- between PCs ----

    private static bool? Tell(SpModUsage to, SpModUsage from) => to.Heard(Encoding.UTF8.GetBytes(from.ToMessage()));

    [Fact]
    public void CopiesOnTheNetworkAddUpOnceHoweverOftenTheySayIt()
    {
        var clock = new SkippingClock();
        var here = new SpModUsage(clock: clock) { CountsNetwork = true };
        var there = new SpModUsage(clock: clock);
        here.Sent();
        there.Sent();
        there.Sent();

        Assert.True(Tell(here, there));
        Assert.False(Tell(here, there));
        there.Sent();
        Assert.False(Tell(here, there));

        Assert.Equal((4, 1, 3, 1), (here.Total, here.ThisPc, here.Network, here.NetworkCopies));

        here.CountsNetwork = false;
        Assert.Equal((1, 0), (here.Total, here.Network));
    }

    [Fact]
    public void ItsOwnMessageAndAnotherCopyOnThisPcAreNotAddedAgain()
    {
        var clock = new SkippingClock();
        var here = new SpModUsage(_folder.FullName, "here", clock) { CountsNetwork = true };
        var beside = new SpModUsage(_folder.FullName, "beside", clock);
        beside.Sent();
        beside.Save();
        here.Sent();

        Assert.False(Tell(here, here));
        Assert.False(Tell(here, beside));

        Assert.Equal((2, 0), (here.Total, here.Network));
    }

    [Fact]
    public void WhatTheNetworkSaidIsKeptOverARestart()
    {
        var clock = new SkippingClock();
        var here = new SpModUsage(_folder.FullName, "here", clock) { CountsNetwork = true };
        var there = new SpModUsage(clock: clock);
        there.Sent();
        Tell(here, there);
        here.Save();

        Assert.Equal(1, new SpModUsage(_folder.FullName, "here", clock) { CountsNetwork = true }.Total);
    }

    [Fact]
    public void AMessageThatMakesNoSenseChangesNothing()
    {
        var clock = new SkippingClock();
        var here = new SpModUsage(clock: clock) { CountsNetwork = true };
        var hour = clock.Now.ToUnixTimeSeconds() / 3600;
        string Copies(params (string Id, object Hours)[] copies) => JsonSerializer.Serialize(new { V = 1, Copies = copies.ToDictionary(c => c.Id, c => c.Hours) });

        Assert.Null(here.Heard("nonsense"u8));
        Assert.Null(here.Heard("""{"V":2,"Copies":{"a":{}}}"""u8));
        Assert.Null(here.Heard(Encoding.UTF8.GetBytes(Copies([.. Enumerable.Range(0, 33).Select(i => ($"id{i}", (object)new { }))]))));
        here.Heard(Encoding.UTF8.GetBytes(Copies(
            ("later", new Dictionary<string, int> { [$"{hour + 5}"] = 900 }),
            ("older", new Dictionary<string, int> { [$"{hour - 40}"] = 900 }),
            ("below", new Dictionary<string, int> { [$"{hour}"] = -900 }),
            (new string('x', 65), new Dictionary<string, int> { [$"{hour}"] = 900 }))));

        Assert.Equal(0, here.Total);
    }

    [Fact]
    public void ADaysMessageFitsInOnePacket()
    {
        var clock = new SkippingClock();
        var start = clock.Now;
        var usage = new SpModUsage(clock: clock);
        for (var hour = 0; hour < 26; hour++)
        {
            clock.Now = start.AddHours(hour);
            for (var i = 0; i < 100; i++) usage.Sent();
        }

        for (var minute = 5; minute < 60; minute += 5)
        {
            clock.Now = start.AddHours(25).AddMinutes(minute);
            usage.Sent();
        }

        Assert.InRange(usage.Total, 2411, 2511);
        Assert.InRange(Encoding.UTF8.GetByteCount(usage.ToMessage()), 1, 1400);
    }

    [Fact]
    public void OnlyAddressesOnTheSameNetworkAreListenedTo()
    {
        var network = (IPAddress.Parse("192.168.1.20"), IPAddress.Parse("255.255.255.0"));

        Assert.Equal(IPAddress.Parse("192.168.1.255"), SpModNeighbours.BroadcastOf(network));
        Assert.True(SpModNeighbours.IsOnThisNetwork(IPAddress.Parse("192.168.1.77"), [network]));
        Assert.False(SpModNeighbours.IsOnThisNetwork(IPAddress.Parse("192.168.2.77"), [network]));
        Assert.False(SpModNeighbours.IsOnThisNetwork(IPAddress.Parse("203.0.113.7"), [network]));
        Assert.False(SpModNeighbours.IsOnThisNetwork(IPAddress.Parse("192.168.1.77"), []));
    }
}
