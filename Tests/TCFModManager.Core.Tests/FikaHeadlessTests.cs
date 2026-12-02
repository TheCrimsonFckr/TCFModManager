using System.Net;
using System.Text;
using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

// OPEN-81 Q7: the in-raid check, against what Chris's 4.1 server (Fika 2.4.6) answered on 2026-12-02.
public sealed class FikaHeadlessTests : IDisposable
{
    private const string Own = "6b01f29404564c2b8805c566";
    private const string Other = "6b01f29404564c2b8805c999";

    private const string Idle = """
        {"headlesses":{"6b01f29404564c2b8805c566":{"WebSocket":{"State":2},"State":1,"Players":[],"Level":0}}}
        """;

    private const string Raid = """
        {"headlesses":{"6b01f29404564c2b8805c566":{"WebSocket":{"State":2},"State":2,"Players":["6b01f29404564c2b8805c566","6ac8acae28793133fcefe63e"],"RequesterSessionID":"6ac8acae28793133fcefe63e","HasNotifiedRequester":false,"Level":17}}}
        """;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "tcfmm-fikaheadless-" + Guid.NewGuid().ToString("N"));

    public FikaHeadlessTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private static async Task<IReadOnlyDictionary<string, int>> Answer(string json)
    {
        using var api = new SptLauncherApi("127.0.0.1:6969", new StaticHandler(json));
        return await api.FikaHeadlessesAsync();
    }

    [Fact]
    public async Task IdleAnswer_ReadsReady()
    {
        var headlesses = await Answer(Idle);

        Assert.Equal(FikaHeadless.Ready, headlesses[Own]);
        Assert.False(FikaHeadless.IsInRaid(headlesses, Own));
    }

    [Fact]
    public async Task RaidAnswer_ReadsInRaid()
    {
        var headlesses = await Answer(Raid);

        Assert.Equal(FikaHeadless.InRaid, headlesses[Own]);
        Assert.True(FikaHeadless.IsInRaid(headlesses, Own));
    }

    [Fact]
    public async Task NoneConnected_IsNotInRaid() =>
        Assert.False(FikaHeadless.IsInRaid(await Answer("""{"headlesses":{}}"""), Own));

    [Fact]
    public void OwnEntryWins_OverAnotherInRaid() =>
        Assert.False(FikaHeadless.IsInRaid(new Dictionary<string, int> { [Own] = FikaHeadless.Ready, [Other] = FikaHeadless.InRaid }, Own));

    [Fact]
    public void UnknownId_OneHeadless_UsesIt() =>
        Assert.True(FikaHeadless.IsInRaid(new Dictionary<string, int> { [Other] = FikaHeadless.InRaid }, null));

    [Fact]
    public void UnknownId_SeveralHeadlesses_WaitsForAnyInRaid()
    {
        Assert.True(FikaHeadless.IsInRaid(new Dictionary<string, int> { [Own] = FikaHeadless.Ready, [Other] = FikaHeadless.InRaid }, "someone-else"));
        Assert.False(FikaHeadless.IsInRaid(new Dictionary<string, int> { [Own] = FikaHeadless.Ready, [Other] = FikaHeadless.Ready }, null));
    }

    [Fact]
    public void ProfileId_ReadFromHeadlessConfig()
    {
        File.WriteAllText(Path.Combine(_root, FikaHeadless.ConfigFileName), $$"""
            {
              "ProfileId": "{{Own}}",
              "BackendUrl": "https://192.168.1.111:6969",
              "StartMinimized": false
            }
            """);

        Assert.Equal(Own, FikaHeadless.ReadProfileId(_root));
    }

    [Fact]
    public void ProfileId_NullWithoutAFile() => Assert.Null(FikaHeadless.ReadProfileId(_root));

    [Fact]
    public void ProfileId_NullForBrokenJson()
    {
        File.WriteAllText(Path.Combine(_root, FikaHeadless.ConfigFileName), "{ not json");
        Assert.Null(FikaHeadless.ReadProfileId(_root));
    }

    private sealed class StaticHandler(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal(SptLauncherApi.FikaHeadlessesPath, request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            });
        }
    }
}
