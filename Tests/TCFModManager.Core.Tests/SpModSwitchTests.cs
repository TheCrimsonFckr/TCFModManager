using System.Net;
using TCFModManager.Core.Services;
using TCFModManager.Core.SpModApi;
using Xunit;
using static TCFModManager.Core.Tests.PausingSpMod;

namespace TCFModManager.Core.Tests;

// OPEN-107 Q13: while requests are switched off nothing is sent to sp-mod, by any copy of the app on this PC.
public sealed class SpModSwitchTests : IDisposable
{
    private const string Pong = """{"success":true,"data":{"message":"pong"}}""";

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("tcfmm-switch-");

    public void Dispose() => _folder.Delete(recursive: true);

    private string OffFile => Path.Combine(_folder.FullName, SpModUsage.OffFileName);

    private SpModUsage Copy(string name) => new(_folder.FullName, name);

    private static async Task<SpModApiRateLimitedException> NotSent(Func<Task> ask)
    {
        var held = await Assert.ThrowsAsync<SpModApiRateLimitedException>(ask);
        Assert.Equal(SpModHold.SwitchedOff, held.Why);
        Assert.True(held.NotSent);
        Assert.Null(held.Until);
        return held;
    }

    // ---- what it stops ----

    [Fact]
    public async Task NothingGoesOutOrIsCountedAPressIncluded()
    {
        var spMod = new PausingSpMod(() => Json(Pong));
        var traffic = spMod.Client.Traffic;
        traffic.Usage.SwitchOff(true);

        await NotSent(() => spMod.Client.PingAsync());
        await NotSent(() => SpModTraffic.AskAnywayAsync(() => spMod.Client.PingAsync()));
        await NotSent(() => SpModTraffic.AutomaticAsync(() => spMod.Client.PingAsync()));
        await NotSent(() => SpModTraffic.BackgroundAsync(() => spMod.Client.PingAsync()));

        Assert.Empty(spMod.Asked);
        Assert.Equal(0, traffic.Usage.Total);
        Assert.Equal(0, traffic.SentThisMinute);
        Assert.Null(traffic.PausedUntil);

        traffic.Usage.SwitchOff(false);
        Assert.True(await spMod.Client.PingAsync());
        Assert.Single(spMod.Asked);
    }

    [Fact]
    public async Task ItIsNotWaitedOutOrAskedForAgain()
    {
        var spMod = new PausingSpMod(() => Json(Pong));
        spMod.Client.Traffic.Usage.SwitchOff(true);
        var asked = 0;

        var held = await NotSent(() => SpModRateLimit.RetryingAsync(
            () =>
            {
                asked++;
                return spMod.Client.PingAsync();
            },
            "Test", CancellationToken.None, clock: spMod.Clock));
        await NotSent(() => new ModCacheService(spMod.Client).FetchAllAsync());

        Assert.Null(SpModRateLimit.WaitFor(held));
        Assert.Equal(1, asked);
        Assert.Empty(spMod.Clock.Waits);
        Assert.Empty(spMod.Asked);
    }

    [Fact]
    public async Task ARequestWaitingForItsPlaceIsNotSentEither()
    {
        var spMod = new PausingSpMod(() => Json(Pong));
        for (var i = 0; i < SpModMinute.Waits; i++) await spMod.Client.PingAsync();

        spMod.Clock.Running.Reset();
        var waiting = Task.Run(() => spMod.Client.PingAsync());
        Assert.True(SpinWait.SpinUntil(() => spMod.Clock.HasWaited, TimeSpan.FromSeconds(10)));

        spMod.Client.Traffic.Usage.SwitchOff(true);
        spMod.Clock.Running.Set();

        await NotSent(() => waiting);
        Assert.Equal(SpModMinute.Waits, spMod.Asked.Count);
    }

    [Fact]
    public async Task ItIsLookedAtAgainRightBeforeSending()
    {
        var spMod = new PausingSpMod(() => Json(Pong));
        var traffic = spMod.Client.Traffic;
        for (var i = 0; i < SpModBudget.AsksFrom; i++) traffic.Usage.Sent();
        traffic.AskToCarryOn = _ =>
        {
            traffic.Usage.SwitchOff(true);
            return Task.FromResult(true);
        };

        await NotSent(() => spMod.Client.PingAsync());

        Assert.Empty(spMod.Asked);
        Assert.Equal(SpModBudget.AsksFrom, traffic.Usage.Total);
    }

    [Fact]
    public async Task NobodyIsAskedToCarryOnWhileItIsOff()
    {
        var spMod = new PausingSpMod(() => Json(Pong));
        var traffic = spMod.Client.Traffic;
        for (var i = 0; i < SpModBudget.AsksFrom; i++) traffic.Usage.Sent();
        var asked = false;
        traffic.AskToCarryOn = _ => Task.FromResult(asked = true);
        traffic.Usage.SwitchOff(true);

        await NotSent(() => spMod.Client.PingAsync());

        Assert.False(asked);
    }

    [Fact]
    public async Task ThePingAfterA403IsNotSentEither()
    {
        PausingSpMod? spMod = null;
        spMod = new PausingSpMod((_, _) =>
        {
            spMod!.Client.Traffic.Usage.SwitchOff(true);
            return new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("error code: 1020") };
        });

        var refused = await Assert.ThrowsAsync<SpModApiException>(() => spMod.Client.GetModAsync("2945"));

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Single(spMod.Asked);
        Assert.Null(spMod.Client.Traffic.PausedUntil);
    }

    // ---- how far it reaches ----

    [Fact]
    public void EveryCopyOnThisPcIsOffAtOnceAndAnyOfThemSwitchesItOnAgain()
    {
        var first = Copy("first");
        var second = Copy("second");
        Assert.False(first.IsOff);

        first.SwitchOff(true);
        Assert.True(second.IsOff);
        Assert.True(Copy("first").IsOff);

        second.SwitchOff(false);
        Assert.False(first.IsOff);
        Assert.False(File.Exists(OffFile));
    }

    [Fact]
    public async Task AFileMadeByHandCountsForTheNextRequestAndNotAsACount()
    {
        var here = Copy("here");
        here.Sent();
        here.Save();
        var traffic = new SpModTraffic(usage: here);
        var sent = 0;
        Task<int> Ask() => traffic.TrackAsync(() => Task.FromResult(++sent));

        await Ask();
        File.WriteAllText(OffFile, "");
        await NotSent(Ask);
        Assert.Equal(1, sent);
        Assert.Equal(1, Copy("beside").Total);

        File.Delete(OffFile);
        await Ask();
        Assert.Equal(2, sent);
    }

    [Fact]
    public void ItTellsThePageAndSwitchingItOffTwiceIsFine()
    {
        var usage = Copy("here");
        var told = 0;
        usage.Changed += (_, _) => told++;

        usage.SwitchOff(true);
        usage.SwitchOff(true);
        Assert.True(usage.IsOff);

        usage.SwitchOff(false);
        usage.SwitchOff(false);
        Assert.False(usage.IsOff);
        Assert.Equal(4, told);
    }

    [Fact]
    public void AFileThatCannotBeMadeStillSwitchesThisCopyOff()
    {
        var inTheWay = Path.Combine(_folder.FullName, "notAFolder");
        File.WriteAllText(inTheWay, "");
        var usage = new SpModUsage(inTheWay, "here");

        usage.SwitchOff(true);
        Assert.True(usage.IsOff);

        usage.SwitchOff(false);
        Assert.False(usage.IsOff);
    }
}
