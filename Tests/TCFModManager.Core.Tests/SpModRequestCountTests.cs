using TCFModManager.Core.SpModApi;
using Xunit;

namespace TCFModManager.Core.Tests;

public class SpModRequestCountTests
{
    [Theory]
    [InlineData("/api/v0/mods", "mods")]
    [InlineData("/api/v0/mods/dependencies", "mods/dependencies")]
    [InlineData("/api/v0/spt/versions", "spt/versions")]
    [InlineData("/api/v0/mod/2945", "mod")]
    [InlineData("/api/v0/mod/com.thecrimsonfuckr.x/versions", "mod/versions")]
    [InlineData("/api/v0/mod/2945/versions/14871/file-tree", "mod/versions/file-tree")]
    [InlineData("/api/v0/addon/7/versions/9/file-tree", "addon/versions/file-tree")]
    public void AnEndpointIsThePathWithoutItsIds(string path, string endpoint) =>
        Assert.Equal(endpoint, SpModRequestCount.EndpointOf(path));

    [Fact]
    public void ARequestCountsForTenAndForSixtySeconds()
    {
        var clock = new PausingSpMod.SkippingClock();
        var count = new SpModRequestCount(clock);
        var start = clock.Now;

        count.Sent("/api/v0/mods");
        clock.Now = start.AddSeconds(9.9);
        count.Sent("/api/v0/addons");
        Assert.Equal((2, 2), (count.Recent().InTenSeconds, count.Recent().InSixtySeconds));

        clock.Now = start.AddSeconds(10);
        Assert.Equal((1, 2), (count.Recent().InTenSeconds, count.Recent().InSixtySeconds));

        clock.Now = start.AddSeconds(60);
        Assert.Equal((0, 1), (count.Recent().InTenSeconds, count.Recent().InSixtySeconds));
        Assert.Equal("addons", Assert.Single(count.Recent().ByEndpoint).Key);

        clock.Now = start.AddSeconds(70);
        Assert.Equal(0, count.Recent().InSixtySeconds);
        Assert.Empty(count.Recent().ByEndpoint);
    }

    [Fact]
    public void TheBusiestMinuteCanStraddleTheClock()
    {
        var clock = new PausingSpMod.SkippingClock();
        var count = new SpModRequestCount(clock);
        var start = clock.Now;

        foreach (var second in new[] { 0, 50, 55, 65, 70, 200 })
        {
            clock.Now = start.AddSeconds(second);
            Assert.Null(count.Sent("/api/v0/mods"));
        }

        Assert.Equal(new SpModRequestSummary(6, start, start.AddSeconds(200), 4, null), count.Take());
        Assert.Null(count.Take());
    }
}
