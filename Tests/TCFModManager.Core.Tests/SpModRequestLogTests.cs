using System.Net;
using TCFModManager.Core.Services;
using TCFModManager.Core.SpModApi;
using Xunit;

namespace TCFModManager.Core.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LogLevelCollection
{
    public const string Name = "Log level";
}

// OPEN-104 D2 and D3: one line for each request to sp-mod, and what never gets into it.
[Collection(LogLevelCollection.Name)]
public sealed class SpModRequestLogTests : IDisposable
{
    private const string Token = "aB3dE6gH9jK2mN5pQ8rS1tU4vW7xY0zC";

    private readonly LogLevel _before = AppLog.MinimumLevel;
    private readonly List<(LogLevel Level, string Area, string Message)> _written = [];

    public SpModRequestLogTests()
    {
        AppLog.MinimumLevel = LogLevel.Debug;
        AppLog.Written += Keep;
    }

    public void Dispose()
    {
        AppLog.Written -= Keep;
        AppLog.MinimumLevel = _before;
    }

    private void Keep(LogLevel level, string area, string message)
    {
        lock (_written) _written.Add((level, area, message));
    }

    private List<(LogLevel Level, string Message)> Http()
    {
        lock (_written) return [.. _written.Where(w => w.Area == SpModRequestLog.Area).Select(w => (w.Level, w.Message))];
    }

    private string Everything()
    {
        lock (_written) return string.Join('\n', _written.Select(w => w.Message));
    }

    private sealed class Answers(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var response = await answer(request, ct);
            response.RequestMessage ??= request;
            return response;
        }
    }

    private static HttpResponseMessage With(HttpResponseMessage response, params (string Name, string Value)[] headers)
    {
        foreach (var (name, value) in headers) response.Headers.TryAddWithoutValidation(name, value);
        return response;
    }

    private static HttpResponseMessage Pong(params (string Name, string Value)[] headers) =>
        With(PausingSpMod.Json("""{"success":true,"data":{"message":"pong"}}"""), headers);

    [Fact]
    public async Task AnAnswerIsOneDebugLine()
    {
        var spMod = new PausingSpMod(() => Pong(("cf-cache-status", "HIT"), ("Age", "6284"), ("x-ratelimit-remaining", "262"), ("Set-Cookie", "secret=1")));

        await spMod.Client.PingAsync();

        var (level, message) = Assert.Single(Http());
        Assert.Equal(LogLevel.Debug, level);
        Assert.Matches(@"^GET /api/v0/ping -> 200 in \d+ ms, 1 KB, cache HIT, age 6284 s$", message);
    }

    [Fact]
    public async Task AnAnswerThatWasNotCachedSaysSo()
    {
        await new PausingSpMod(() => Pong()).Client.PingAsync();

        Assert.Matches(@"^GET /api/v0/ping -> 200 in \d+ ms, 1 KB, cache none, age none$", Assert.Single(Http()).Message);
    }

    [Theory]
    [InlineData(LogLevel.Debug)]
    [InlineData(LogLevel.Info)]
    public async Task ABlockIsWrittenOnceWhateverTheLevelWithWhatWentOutBeforeIt(LogLevel minimum)
    {
        AppLog.MinimumLevel = minimum;
        var spMod = new PausingSpMod((request, _) => request.RequestUri!.AbsolutePath.EndsWith("/mods", StringComparison.Ordinal)
            ? With(PausingSpMod.Blocked(3361), ("CF-RAY", "a7148f758c9d0b56-AMS"))
            : Pong());

        for (var i = 0; i < 3; i++) await spMod.Client.PingAsync();
        spMod.Clock.Now += TimeSpan.FromSeconds(30);
        await spMod.Client.PingAsync();
        await Assert.ThrowsAsync<SpModApiRateLimitedException>(() => spMod.Client.GetModsAsync(new ModsQuery { Page = 13 }));

        var (_, message) = Assert.Single(Http(), l => l.Level == LogLevel.Warn);
        Assert.Matches(
            @"^GET /api/v0/mods\?page=13 -> 429 in \d+ ms, Retry-After 3361 s, cache none, age none, ray a7148f758c9d0b56-AMS, sent 2 in 10 s, 5 in 60 s \(ping 4, mods 1\)$",
            message);
        Assert.Equal(minimum == LogLevel.Debug ? 5 : 1, Http().Count);
        Assert.Single(Everything().Split('\n'), l => l.Contains("429"));
    }

    [Fact]
    public async Task ARequestHeldBackByAPauseSaysWhenItEnds()
    {
        var spMod = new PausingSpMod(() => PausingSpMod.Blocked(3600));

        await Assert.ThrowsAsync<SpModApiRateLimitedException>(() => spMod.Client.PingAsync());
        await Assert.ThrowsAsync<SpModApiRateLimitedException>(() => spMod.Client.PingAsync());

        var end = spMod.Clock.Now.AddHours(1).ToLocalTime().ToString("HH:mm:ss");
        Assert.Equal((LogLevel.Debug, $"GET /api/v0/ping -> not sent, paused until {end}"), Http()[1]);
        Assert.Single(spMod.Asked);
        Assert.Equal(1, spMod.Client.Traffic.Requests.Recent().InSixtySeconds);
    }

    [Fact]
    public async Task ARequestHeldBackBySwitchingThemOffSaysSo()
    {
        var spMod = new PausingSpMod(() => PausingSpMod.Json("{}"));
        spMod.Client.Traffic.Usage.SwitchOff(true);

        await Assert.ThrowsAsync<SpModApiRateLimitedException>(() => spMod.Client.PingAsync());

        Assert.Equal([(LogLevel.Debug, "GET /api/v0/ping -> not sent, requests are switched off")], Http());
    }

    [Fact]
    public async Task TurningDebugModeOnAsksDuringAPauseOnceAMinute()
    {
        var spMod = new PausingSpMod(() => PausingSpMod.Blocked(3600));
        await Assert.ThrowsAsync<SpModApiRateLimitedException>(() => spMod.Client.PingAsync());

        Task TurnOn() => Assert.ThrowsAsync<SpModApiRateLimitedException>(() =>
            SpModTraffic.AskAnywayAsync(() => spMod.Client.GetModAsync(SelfMod.ModId)));

        await TurnOn();
        await TurnOn();
        spMod.Clock.Now += TimeSpan.FromMinutes(1);
        await TurnOn();

        Assert.Collection(Http().Skip(1),
            l => Assert.StartsWith("GET /api/v0/mod/2945 -> 429 in ", l.Message),
            l => Assert.StartsWith("GET /api/v0/mod/2945 -> not sent, paused until ", l.Message),
            l => Assert.StartsWith("GET /api/v0/mod/2945 -> 429 in ", l.Message));
    }

    [Fact]
    public async Task ATimeoutACancelAndNoConnectionReadDifferently()
    {
        static async Task<HttpResponseMessage> Never(HttpRequestMessage _, CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException();
        }

        var slow = new SpModApiClient(new HttpClient(new Answers(Never)), new SpModApiOptions { Timeout = TimeSpan.FromMilliseconds(100) });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => slow.PingAsync());

        using var stop = new CancellationTokenSource(50);
        var patient = new SpModApiClient(new HttpClient(new Answers(Never)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => patient.PingAsync(stop.Token));

        var offline = new SpModApiClient(new HttpClient(new Answers((_, _) =>
            throw new HttpRequestException(HttpRequestError.NameResolutionError, "No such host is known."))));
        await Assert.ThrowsAsync<HttpRequestException>(() => offline.PingAsync());

        Assert.Collection(Http(),
            l => Assert.Matches(@"^GET /api/v0/ping -> no reply after \d+ ms, timed out$", l.Message),
            l => Assert.Matches(@"^GET /api/v0/ping -> cancelled after \d+ ms$", l.Message),
            l => Assert.Matches(@"^GET /api/v0/ping -> no reply after \d+ ms, NameResolutionError: No such host is known\.$", l.Message));
    }

    [Fact]
    public async Task ARefusalHasCloudflaresIdForIt()
    {
        var spMod = new PausingSpMod(() => With(
            new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("") }, ("CF-RAY", "a71-AMS")));

        await Assert.ThrowsAsync<SpModApiException>(() => spMod.Client.PingAsync());

        Assert.Matches(@"^GET /api/v0/ping -> 502 in \d+ ms, 0 KB, cache none, age none, ray a71-AMS$", Assert.Single(Http()).Message);
    }

    [Fact]
    public async Task ALongQueryIsReadableAndCut()
    {
        var spMod = new PausingSpMod(() => PausingSpMod.Json("""{"success":true,"data":{}}"""));
        var mods = string.Join(',', Enumerable.Range(1, 100).Select(i => $"{i}:1.0.0")) + "\nWARN  [Http] made up";

        await spMod.Client.GetModDependenciesAsync("5:1.0.0\nmade up", "4.1.6");
        await spMod.Client.GetModDependenciesAsync(mods, "4.1.6");

        Assert.StartsWith("GET /api/v0/mods/dependencies?mods=5:1.0.0 made up&spt_version=4.1.6 -> 200 ", Http()[0].Message);
        var query = Http()[1].Message.Split(" -> ")[0].Split('?')[1];
        Assert.Equal(("mods=" + mods)[..SpModRequestLog.MaxQueryLength] + "...", query);
    }

    [Fact]
    public async Task DebugLinesStartAndStopWithTheLevel()
    {
        var client = new PausingSpMod(() => Pong()).Client;

        AppLog.MinimumLevel = LogLevel.Info;
        await client.PingAsync();
        Assert.Empty(Http());

        AppLog.MinimumLevel = LogLevel.Debug;
        await client.PingAsync();
        Assert.Single(Http());

        AppLog.MinimumLevel = LogLevel.Info;
        await client.PingAsync();
        Assert.Single(Http());
    }

    [Fact]
    public async Task ADownloadNamesTheHostItWasSentToAndNoQueryOrCookie()
    {
        var folder = Directory.CreateTempSubdirectory("tcfmm-requestlog-");
        try
        {
            var jar = new Answers((request, _) =>
            {
                Assert.Equal("session=cookiesecret", request.Headers.GetValues("Cookie").Single());
                return Task.FromResult(With(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent([1, 2, 3]),
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://files.example/x.zip?sig=hostsecret"),
                }, ("Set-Cookie", "session=replysecret")));
            });
            var http = new HttpClient(jar);
            http.DefaultRequestHeaders.Add("Cookie", "session=cookiesecret");
            using var service = new ModDownloadService(http);

            await service.DownloadAsync("https://sp-mod.com/mod/download/2945/tcf-mod-manager/2.0.3?key=linksecret", Path.Combine(folder.FullName, "x.zip"));

            Assert.Matches(@"^GET /mod/download/2945/tcf-mod-manager/2\.0\.3 -> 200, headers in \d+ ms from files\.example$", Assert.Single(Http()).Message);
            Assert.DoesNotContain("secret", Everything());
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ADownloadSpModRefusesItselfSaysIfTheReplyWasCached()
    {
        using var service = new ModDownloadService(new HttpClient(new Answers((_, _) => Task.FromResult(With(
            new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("") }, ("cf-cache-status", "DYNAMIC"))))));

        await Assert.ThrowsAnyAsync<HttpRequestException>(() =>
            service.DownloadAsync("https://sp-mod.com/mod/download/1/a/1.0.0", Path.Combine(Path.GetTempPath(), "tcfmm-requestlog.zip")));

        Assert.Matches(@"^GET /mod/download/1/a/1\.0\.0 -> 503, headers in \d+ ms, cache DYNAMIC, age none$", Assert.Single(Http()).Message);
    }

    [Theory]
    [InlineData("https://sp-mod.com/list/126308/addons/" + Token)]
    [InlineData("https://sp-mod.com/list/126308/addons?share_token=" + Token)]
    public async Task AHiddenListsTokenIsNeverWritten(string address)
    {
        using var answered = new HttpClient(new Answers((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("no") })));
        using var offline = new HttpClient(new Answers((_, _) => throw new HttpRequestException("offline")));
        using var stopped = new CancellationTokenSource();
        using var cancelled = new HttpClient(new Answers((_, ct) => { stopped.Cancel(); ct.ThrowIfCancellationRequested(); throw new InvalidOperationException(); }));

        await SpModListImport.ReadAsync(address, answered, "TCFModManager/1.0");
        await SpModListImport.ReadAsync(address, offline, "TCFModManager/1.0");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SpModListImport.ReadAsync(address, cancelled, "TCFModManager/1.0", stopped.Token));

        Assert.Collection(Http(),
            l => Assert.Matches(@"^GET /list/126308/addons -> 403 in \d+ ms, 1 KB, cache none, age none, ray none$", l.Message),
            l => Assert.Matches(@"^GET /list/126308/addons -> no reply after \d+ ms, Unknown: offline$", l.Message),
            l => Assert.Matches(@"^GET /list/126308/addons -> cancelled after \d+ ms$", l.Message));
        Assert.DoesNotContain(Token, Everything());
    }

    [Fact]
    public async Task TheCountIsWrittenOnceAnHourWithDebugOff()
    {
        AppLog.MinimumLevel = LogLevel.Info;
        var remaining = new Queue<(string, string)[]>(
        [
            [("x-ratelimit-remaining", "240")],
            [("x-ratelimit-remaining", "12"), ("cf-cache-status", "HIT")],
            [("x-ratelimit-remaining", "251")],
        ]);
        var spMod = new PausingSpMod(() => Pong(remaining.TryDequeue(out var headers) ? headers : []));
        var start = spMod.Clock.Now;

        for (var i = 0; i < 3; i++) await spMod.Client.PingAsync();
        spMod.Clock.Now = start.AddMinutes(59);
        await spMod.Client.PingAsync();
        Assert.Empty(Http());

        spMod.Clock.Now = start.AddMinutes(60);
        await spMod.Client.PingAsync();

        string Local(DateTimeOffset at) => at.ToLocalTime().ToString("HH:mm");
        Assert.Equal(
            (LogLevel.Info, $"4 API request(s) to sp-mod from {Local(start)} to {Local(start.AddMinutes(59))}, 3 in the busiest minute, lowest x-ratelimit-remaining 240"),
            Assert.Single(Http()));

        spMod.Client.LogRequestCount();
        spMod.Client.LogRequestCount();
        Assert.Equal(2, Http().Count);
        Assert.StartsWith("1 API request(s) to sp-mod from ", Http()[1].Message);
        Assert.EndsWith("lowest x-ratelimit-remaining none", Http()[1].Message);
    }
}
