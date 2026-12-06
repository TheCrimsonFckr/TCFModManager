using System.Net;
using System.Text;
using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

// OPEN-87 S1: the raid check, against what Chris's 4.1 server (Fika 2.4.6) answered on 2026-12-06.
public sealed class FikaRaidsTests
{
    private const string Idle = """
        [{"nickname":"TheCrimsonZero","level":21,"activity":0,"activityStartedTimestamp":1796576727,"raidInformation":null}]
        """;

    private const string InRaid = """
        [{"nickname":"TheCrimsonZero","level":21,"activity":1,"activityStartedTimestamp":1796576869,"raidInformation":{"location":"factory4_day","side":0,"time":0,"started":true,"matchId":"6ac8acae28793133fcefe63e"}}]
        """;

    private const string NoHeadless = """{"headlesses":{}}""";

    private const string HeadlessInRaid = """
        {"headlesses":{"6b01f29404564c2b8805c566":{"WebSocket":{"State":2},"State":2,"Players":[],"Level":17}}}
        """;

    private static async Task<RaidState> Ask(string? presence, string? headlesses)
    {
        using var api = new SptLauncherApi("127.0.0.1:6969", new RouteHandler(presence, headlesses));
        return await FikaRaids.AskAsync(api);
    }

    [Fact]
    public async Task Idle_IsNoRaid() => Assert.Equal(RaidState.None, await Ask(Idle, NoHeadless));

    [Fact]
    public async Task PlayerInRaid_IsRunning() => Assert.Equal(RaidState.Running, await Ask(InRaid, NoHeadless));

    [Fact]
    public async Task HeadlessInRaid_IsRunning() => Assert.Equal(RaidState.Running, await Ask(Idle, HeadlessInRaid));

    [Fact]
    public async Task NobodyConnected_IsNoRaid() => Assert.Equal(RaidState.None, await Ask("[]", NoHeadless));

    [Fact]
    public async Task EmptyBody_IsUnknown() => Assert.Equal(RaidState.Unknown, await Ask("", NoHeadless));

    [Fact]
    public async Task NoFika_IsUnknown() => Assert.Equal(RaidState.Unknown, await Ask(null, null));

    [Fact]
    public async Task HeadlessUnanswered_IsUnknown() => Assert.Equal(RaidState.Unknown, await Ask(Idle, null));

    [Fact]
    public async Task RaidSeenOnOneRoute_IsRunning_EvenIfTheOtherFails() => Assert.Equal(RaidState.Running, await Ask(InRaid, null));

    [Fact]
    public async Task Presence_ReadsNicknameAndActivity()
    {
        using var api = new SptLauncherApi("127.0.0.1:6969", new RouteHandler(InRaid, null));
        var players = await api.FikaPresenceAsync();

        Assert.Equal("TheCrimsonZero", Assert.Single(players).Nickname);
        Assert.Equal(FikaRaids.InRaid, players[0].Activity);
    }

    private sealed class RouteHandler(string? presence, string? headlesses) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            var body = request.RequestUri!.AbsolutePath switch
            {
                SptLauncherApi.FikaPresencePath => presence,
                SptLauncherApi.FikaHeadlessesPath => headlesses,
                _ => null,
            };

            return Task.FromResult(body is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("Not Found") }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }
}
