using System.Net;
using TCFModManager.Core.Services;
using TCFModManager.Core.SpModApi;
using Xunit;
using static TCFModManager.Core.Tests.PausingSpMod;

namespace TCFModManager.Core.Tests;

// OPEN-107 Q15: downloads keep to what sp-mod's website takes in a minute, and wait out the check it puts in front of a busy connection.
public sealed class SpModWebPaceTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("tcfmm-web-");

    public void Dispose() => _folder.Delete(recursive: true);

    private string Part(int number = 0) => Path.Combine(_folder.FullName, $"{number}.part");

    private sealed class Site(SkippingClock clock, Func<int, HttpResponseMessage>? answer = null) : HttpMessageHandler
    {
        public List<DateTimeOffset> AskedAt { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            int number;
            lock (AskedAt)
            {
                number = AskedAt.Count;
                AskedAt.Add(clock.Now);
            }

            var response = answer?.Invoke(number) ?? File();
            response.RequestMessage = request;
            return Task.FromResult(response);
        }

        public static HttpResponseMessage File() => new(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) };

        public static HttpResponseMessage Challenge()
        {
            var response = new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("<html>Just a moment...</html>") };
            response.Headers.TryAddWithoutValidation("cf-mitigated", "challenge");
            return response;
        }
    }

    private sealed class Heard : IProgress<DownloadRetry>
    {
        public List<DownloadRetry> Items { get; } = [];

        public void Report(DownloadRetry value) => Items.Add(value);
    }

    private static DownloadRetryPolicy Quick() => new([], [], TimeSpan.Zero) { RateLimitDelay = TimeSpan.FromMilliseconds(20) };

    [Fact]
    public async Task NoMinuteHoldsMoreDownloadsThanTheWebsiteTakes()
    {
        var clock = new SkippingClock();
        var site = new Site(clock);
        using var service = new ModDownloadService(new HttpClient(site)) { WebPace = new SpModWebPace(clock) };
        var heard = new Heard();

        for (var i = 0; i < 20; i++)
            await service.DownloadRetryingAsync($"https://sp-mod.com/mod/download/{i}/mod/1.0.0", Part(i), retrying: heard);

        Assert.Equal(20, site.AskedAt.Count);
        Assert.Equal(SpModWebMinute.Waits, site.AskedAt.Max(from => site.AskedAt.Count(at => at >= from && at - from < TimeSpan.FromSeconds(60))));
        Assert.Contains(heard.Items, r => r is { State: DownloadRetryState.Held, Cause: DownloadRetryCause.RateLimited, Host: "sp-mod.com" });
        Assert.Equal(DownloadRetryState.Resumed, heard.Items[^1].State);
    }

    [Fact]
    public async Task DownloadsAskedForTogetherCannotShareAPlace()
    {
        var clock = new StoppedClock();
        var site = new Site(new SkippingClock());
        using var service = new ModDownloadService(new HttpClient(site)) { WebPace = new SpModWebPace(clock) };
        using var cancel = new CancellationTokenSource();

        var all = Enumerable.Range(0, 30)
            .Select(i => Task.Run(() => service.DownloadRetryingAsync($"https://sp-mod.com/mod/download/{i}/mod/1.0.0", Part(i), ct: cancel.Token)))
            .ToList();
        while (all.Count(t => t.IsCompletedSuccessfully) + clock.Waiting < all.Count) await Task.Delay(10);

        Assert.Equal(SpModWebMinute.Waits, site.AskedAt.Count);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.WhenAll(all));
    }

    // Time stands still, and a wait never ends.
    private sealed class StoppedClock : TimeProvider
    {
        private int _waiting;

        public int Waiting => _waiting;

        public override DateTimeOffset GetUtcNow() => new(2027, 1, 1, 20, 0, 0, TimeSpan.Zero);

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
    public async Task AnotherHostTakesNoPlace()
    {
        var clock = new SkippingClock();
        using var service = new ModDownloadService(new HttpClient(new Site(clock))) { WebPace = new SpModWebPace(clock) };

        for (var i = 0; i < 20; i++) await service.DownloadRetryingAsync($"https://github.com/a/{i}.zip", Part(i));

        Assert.Empty(clock.Waits);
    }

    [Fact]
    public async Task APageOpenedFromTheAppTakesAPlaceToo()
    {
        var clock = new SkippingClock();
        var pace = new SpModWebPace(clock);
        using var service = new ModDownloadService(new HttpClient(new Site(clock))) { WebPace = pace };
        foreach (var address in new[] { null, "", "not an address", "https://github.com/a", "https://notsp-mod.com/mod/1" }) pace.Opened(address);
        for (var i = 1; i < SpModWebMinute.Waits; i++) pace.Opened("https://sp-mod.com/mod/2945/tcf-mod-manager");

        await service.DownloadRetryingAsync("https://sp-mod.com/mod/download/1/mod/1.0.0", Part(1));
        Assert.Empty(clock.Waits);
        await service.DownloadRetryingAsync("https://sp-mod.com/mod/download/2/mod/1.0.0", Part(2));

        Assert.Equal([TimeSpan.FromSeconds(60)], clock.Waits);
    }

    [Fact]
    public async Task SpModsBrowserCheckIsWaitedOut()
    {
        var site = new Site(new SkippingClock(), i => i < 2 ? Site.Challenge() : Site.File());
        using var service = new ModDownloadService(new HttpClient(site)) { RetryPolicy = Quick() };
        var heard = new Heard();

        await service.DownloadRetryingAsync("https://sp-mod.com/mod/download/1/mod/1.0.0", Part(), retrying: heard);

        Assert.Equal([1, 2, 3], File.ReadAllBytes(Part()));
        Assert.Equal(3, site.AskedAt.Count);
        Assert.All(heard.Items, r => Assert.Equal(DownloadRetryCause.RateLimited, r.Cause));
    }

    [Fact]
    public async Task ABrowserCheckThatStaysIsGivenUpOn()
    {
        var site = new Site(new SkippingClock(), _ => Site.Challenge());
        using var service = new ModDownloadService(new HttpClient(site)) { RetryPolicy = Quick() };

        var failure = await Assert.ThrowsAsync<DownloadHttpException>(
            () => service.DownloadRetryingAsync("https://sp-mod.com/mod/download/1/mod/1.0.0", Part()));

        Assert.True(failure.IsChallenge);
        Assert.Equal(1 + DownloadRetryPolicy.Default.MaxChallenges, site.AskedAt.Count);
    }

    [Fact]
    public async Task AFileHostsOwnBrowserCheckIsARefusal()
    {
        var site = new Site(new SkippingClock(), _ => Site.Challenge());
        using var service = new ModDownloadService(new HttpClient(site)) { RetryPolicy = Quick() };

        var failure = await Assert.ThrowsAsync<DownloadHttpException>(() => service.DownloadRetryingAsync("https://files.example/mod.zip", Part()));

        Assert.False(failure.IsChallenge);
        Assert.Single(site.AskedAt);
    }
}
