using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using TCFModManager.Core.SpModApi;
using Xunit;
using static TCFModManager.Core.Tests.PausingSpMod;

namespace TCFModManager.Core.Tests;

// OPEN-102 S0 part 1: a catalog, addon or description read doesn't wait out sp-mod's 429s for ever.
public class CatalogReadRateLimitTests
{
    private static async Task<int> ReadAsync(string what, SpModApiClient api, IProgress<TimeSpan>? waiting = null) => what == "mods"
        ? (await new ModCacheService(api).FetchAllAsync(waiting: waiting)).Listings.Count
        : (await new AddonCacheService(api).FetchAllAsync(waiting: waiting)).Listings.Count;

    private sealed class Noted : IProgress<TimeSpan>
    {
        public List<TimeSpan> Waits { get; } = [];

        public void Report(TimeSpan value) => Waits.Add(value);
    }

    [Theory]
    [InlineData("mods")]
    [InlineData("addons")]
    public async Task AReadThatOnlyEverGets429StopsAfterThreeWaits(string what)
    {
        var spMod = new PausingSpMod(() => Blocked(40));
        var noted = new Noted();

        await Assert.ThrowsAsync<SpModApiRateLimitedException>(() => ReadAsync(what, spMod.Client, noted).WaitAsync(TimeSpan.FromSeconds(20)));

        Assert.Equal(4, spMod.Asked.Count);
        Assert.Equal([.. Enumerable.Repeat(TimeSpan.FromSeconds(40), 3)], spMod.Clock.Waits);
        Assert.Equal(spMod.Clock.Waits, noted.Waits);
    }

    [Theory]
    [InlineData("mods")]
    [InlineData("addons")]
    public async Task WithNoRetryAfterItWaitsTwentySecondsNotFive(string what)
    {
        var spMod = new PausingSpMod(() => Blocked(null));

        await Assert.ThrowsAsync<SpModApiRateLimitedException>(() => ReadAsync(what, spMod.Client).WaitAsync(TimeSpan.FromSeconds(20)));

        Assert.Equal([.. Enumerable.Repeat(TimeSpan.FromSeconds(20), 3)], spMod.Clock.Waits);
    }

    [Theory]
    [InlineData("mods")]
    [InlineData("addons")]
    public async Task AReadThatIsLetBackInHasEveryPage(string what)
    {
        var spMod = new PausingSpMod(() => Page(1, 3), () => Blocked(30), () => Page(2, 3), () => Blocked(30), () => Page(3, 3, count: 7));

        Assert.Equal(107, await ReadAsync(what, spMod.Client).WaitAsync(TimeSpan.FromSeconds(20)));

        Assert.Equal(5, spMod.Asked.Count);
        Assert.Equal(2, spMod.Clock.Waits.Count);
    }

    // sp-mod's API docs: 40 requests in 10 seconds, 200 in 60. The rest is for everything else the app asks.
    [Theory]
    [InlineData("mods")]
    [InlineData("addons")]
    public async Task AWholeReadStaysWellUnderWhatSpModAllows(string what)
    {
        var spMod = new PausingSpMod((_, i) => Page(i + 1, 51));

        Assert.Equal(51 * 50, await ReadAsync(what, spMod.Client).WaitAsync(TimeSpan.FromSeconds(60)));

        int MostIn(double seconds) => spMod.AskedAt.Max(from => spMod.AskedAt.Count(at => at >= from && at < from.AddSeconds(seconds)));
        Assert.InRange(MostIn(10), 1, 28);
        Assert.InRange(MostIn(60), 1, 160);
    }

    [Fact]
    public async Task ReadingDescriptionsStopsAtTheFirstModThatIsStillRefused()
    {
        var path = Path.Combine(Path.GetTempPath(), $"headless-advice-{Guid.NewGuid():N}.json");
        try
        {
            var spMod = new PausingSpMod(() => Blocked(40));
            var service = new HeadlessAdviceService(spMod.Client, new HeadlessAdviceStore(path), TimeSpan.Zero);

            var resolved = await service
                .ResolveAsync([HeadlessSubject.ForMod(1, null), HeadlessSubject.ForMod(2, null), HeadlessSubject.ForMod(3, null)])
                .WaitAsync(TimeSpan.FromSeconds(20));

            Assert.Empty(resolved);
            Assert.Equal(4, spMod.Asked.Count);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ARateLimitedPageIsNotAlsoTreatedAsAServerFault() =>
        Assert.Null(DownloadRetryPolicy.Default.PageDelay(
            new SpModApiRateLimitedException(null, "HTTP 429", TimeSpan.FromSeconds(40)), 0, CancellationToken.None));
}
