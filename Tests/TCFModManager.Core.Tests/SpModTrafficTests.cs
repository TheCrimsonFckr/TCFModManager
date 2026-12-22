using System.Net;
using System.Net.Http.Headers;
using System.Text;
using TCFModManager.Core.SpModApi;
using Xunit;

namespace TCFModManager.Core.Tests;

// OPEN-100 P6: a background lookup waits until nothing else in the app is asking sp-mod.
public class SpModTrafficTests
{
    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(3);

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 22, 10, 24, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Handler(Func<Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => answer();
    }

    private static HttpResponseMessage Pong() => new(HttpStatusCode.OK)
    {
        Content = new StringContent("""{"success":true,"data":{"message":"pong"}}""", Encoding.UTF8, "application/json"),
    };

    private static SpModApiClient Client(Clock clock, Func<Task<HttpResponseMessage>> answer) =>
        new(new HttpClient(new Handler(answer)), traffic: new SpModTraffic(clock));

    [Fact]
    public async Task ItIsQuietOnceTheLastAnswerIsOldEnough()
    {
        var clock = new Clock();
        var release = new TaskCompletionSource<HttpResponseMessage>();
        var api = Client(clock, () => release.Task);

        Assert.True(api.Traffic.QuietFor > Quiet);

        var asking = api.PingAsync();
        clock.Now += TimeSpan.FromMinutes(1);
        Assert.Equal(TimeSpan.Zero, api.Traffic.QuietFor);

        release.SetResult(Pong());
        Assert.True(await asking);
        Assert.Equal(TimeSpan.Zero, api.Traffic.QuietFor);

        clock.Now += Quiet;
        Assert.Equal(Quiet, api.Traffic.QuietFor);
        await api.Traffic.WhenQuietAsync(Quiet);
    }

    [Fact]
    public async Task ABackgroundLookupDoesNotCount()
    {
        var clock = new Clock();
        var api = Client(clock, () => Task.FromResult(Pong()));

        Assert.True(await SpModTraffic.BackgroundAsync(() => api.PingAsync()));
        Assert.True(api.Traffic.QuietFor > Quiet);

        Assert.True(await api.PingAsync());
        Assert.Equal(TimeSpan.Zero, api.Traffic.QuietFor);
    }

    [Fact]
    public async Task AWaitSpModAskedForCountsAsBusy()
    {
        var clock = new Clock();
        var api = Client(clock, () =>
        {
            var limited = new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("{}") };
            limited.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(49));
            return Task.FromResult(limited);
        });

        await Assert.ThrowsAsync<SpModApiRateLimitedException>(() => api.PingAsync());
        Assert.Equal(TimeSpan.FromSeconds(-49), api.Traffic.QuietFor);

        clock.Now += TimeSpan.FromSeconds(52);
        Assert.Equal(Quiet, api.Traffic.QuietFor);
    }

    [Fact]
    public async Task ALookupGoesOnlyAfterTheOthersHaveFinished()
    {
        var release = new TaskCompletionSource<HttpResponseMessage>();
        var api = new SpModApiClient(new HttpClient(new Handler(() => release.Task)));

        var asking = api.PingAsync();
        var waiting = api.Traffic.WhenQuietAsync(TimeSpan.FromMilliseconds(200));

        await Task.Delay(500);
        Assert.False(waiting.IsCompleted);

        release.SetResult(Pong());
        await asking;
        await waiting.WaitAsync(TimeSpan.FromSeconds(10));
    }
}
