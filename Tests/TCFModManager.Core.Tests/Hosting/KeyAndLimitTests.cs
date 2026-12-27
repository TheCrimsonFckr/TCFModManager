using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using TCFModManager.Core.ServerMap;
using Xunit;

namespace TCFModManager.Core.Tests.Hosting;

// OPEN-103 S19: when the key goes out, and how much of an answer is read.
[Collection("Server map host")]
public class KeyAndLimitTests : IAsyncLifetime
{
    private const string Key = "K7Q2-9FJM-3XBA-TW4N-P6HD-R2VC";
    private const string Hello = """{ "protocol": 1, "hasList": true }""";
    private const string NamedHello = """{ "protocol": 1, "hasList": true, "serverName": "HOST-PC" }""";

    private readonly List<(string Path, string? Key)> _seen = [];
    private readonly X509Certificate2 _certificate = Make();
    private readonly X509Certificate2 _other = Make();

    private WebApplication? _server;
    private int _port;
    private Func<HttpContext, Task> _answer = context => context.Response.WriteAsync(
        context.Request.Headers.ContainsKey(ServerMapEndpoint.KeyHeaderName) ? NamedHello : Hello);

    public async Task InitializeAsync()
    {
        _server = await StartAsync(0, _certificate);
        _port = new Uri(_server.Urls.First()).Port;
    }

    public async Task DisposeAsync()
    {
        if (_server is not null) await _server.DisposeAsync();
        _certificate.Dispose();
        _other.Dispose();
    }

    private async Task<WebApplication> StartAsync(int port, X509Certificate2 certificate)
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrelCore().UseKestrelHttpsConfiguration()
            .ConfigureKestrel(o => o.Listen(IPAddress.Loopback, port, l => l.UseHttps(certificate)));
        var app = builder.Build();
        app.Run(context =>
        {
            var key = context.Request.Headers[ServerMapEndpoint.KeyHeaderName];
            lock (_seen) _seen.Add((context.Request.Path, key.Count == 0 ? null : key.ToString()));
            return _answer(context);
        });
        await app.StartAsync();
        return app;
    }

    private static X509Certificate2 Make()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null);
    }

    private ServerMapClient Client(string? pin = null, TimeSpan? timeout = null) =>
        ServerMapClient.TryCreate(new ServerMapEndpoint("127.0.0.1", _port, pin, Key), timeout)!;

    // ---- the key ----

    [Fact]
    public async Task TheFirstHelloToANewServerCarriesNoKey_AndThePcNameStillComes()
    {
        using var client = Client();

        var probe = await client.HelloAsync();

        Assert.Equal([(ServerMapClient.HelloPath, null), (ServerMapClient.HelloPath, Key)], _seen);
        Assert.True(probe.Found);
        Assert.True(probe.PinnedOnThisConnection);
        Assert.Equal(ServerCertificatePin.Thumbprint(_certificate), probe.ActualThumbprint);
        Assert.Equal("HOST-PC", probe.Hello!.ServerName);
    }

    [Fact]
    public async Task AKnownServerGetsTheKeyAtOnce()
    {
        using var client = Client(ServerCertificatePin.Thumbprint(_certificate));

        var probe = await client.HelloAsync();

        Assert.Equal([(ServerMapClient.HelloPath, Key)], _seen);
        Assert.Equal("HOST-PC", probe.Hello!.ServerName);
    }

    [Fact]
    public async Task SomethingThatIsNotAServerMapNeverGetsTheKey()
    {
        _answer = context =>
        {
            context.Response.StatusCode = 404;
            return Task.CompletedTask;
        };
        using var client = Client();

        Assert.False((await client.HelloAsync()).Found);
        await client.ListAsync();
        await client.ClientsAsync(null);

        Assert.NotEmpty(_seen);
        Assert.All(_seen, s => Assert.Null(s.Key));
    }

    [Fact]
    public async Task AskingForTheListFirst_StillMeetsTheServerWithoutTheKey()
    {
        using var client = Client();

        await client.ListAsync();

        Assert.Equal((ServerMapClient.HelloPath, null), _seen[0]);
        Assert.Equal((ServerMapClient.ListPath, Key), _seen[^1]);
    }

    [Fact]
    public async Task AnotherCertificateAfterTheFirstHello_IsRefused_AndGetsNoKey()
    {
        using var client = Client();
        Assert.True((await client.HelloAsync()).Found);

        await _server!.DisposeAsync();
        _seen.Clear();
        _server = await StartAsync(_port, _other);

        Assert.Equal(ServerMapProblem.CertificateRejected, (await client.ClientsAsync(null)).Problem);
        Assert.Empty(_seen);
    }

    // ---- the size ----

    private static async Task Endless(HttpContext context)
    {
        var chunk = new byte[64 * 1024];
        Array.Fill(chunk, (byte)' ');
        try
        {
            while (!context.RequestAborted.IsCancellationRequested) await context.Response.Body.WriteAsync(chunk, context.RequestAborted);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException)
        {
        }
    }

    private ServerMapClient Known() => Client(ServerCertificatePin.Thumbprint(_certificate), TimeSpan.FromSeconds(60));

    [Fact]
    public async Task AnEndlessHelloIsNotAServerMap()
    {
        _answer = Endless;
        using var client = Known();

        Assert.Equal(ServerMapProblem.NotServerMap, (await client.HelloAsync().WaitAsync(TimeSpan.FromSeconds(20))).Problem);
    }

    [Fact]
    public async Task AnEndlessListOrMapIsTooLarge()
    {
        _answer = context => context.Request.Path == ServerMapClient.HelloPath ? context.Response.WriteAsync(Hello) : Endless(context);
        using var client = Known();

        Assert.Equal(ServerMapProblem.TooLarge, (await client.ListAsync().WaitAsync(TimeSpan.FromSeconds(20))).Problem);
        Assert.Equal(ServerMapProblem.TooLarge, (await client.ClientsAsync(null).WaitAsync(TimeSpan.FromSeconds(20))).Problem);
        Assert.Equal(ServerMapProblem.TooLarge, (await client.ProfileAsync("6ac8acae28793133fcefe63e", null).WaitAsync(TimeSpan.FromSeconds(20))).Problem);
    }

    [Fact]
    public async Task ABigProfileStillComes()
    {
        var filler = new string('x', 30 * 1024 * 1024);
        _answer = context => context.Request.Path == ServerMapClient.HelloPath
            ? context.Response.WriteAsync(Hello)
            : context.Response.WriteAsync($$"""{ "hidden": true, "filler": "{{filler}}" }""");
        using var client = Known();

        var result = await client.ProfileAsync("6ac8acae28793133fcefe63e", null);

        Assert.Equal((ServerMapProblem.None, ServerMapProfileState.Hidden), (result.Problem, result.State));
    }

    [Fact]
    public async Task AnAnswerThatStartsAndNeverEnds_TimesOut()
    {
        _answer = async context =>
        {
            await context.Response.WriteAsync("{");
            await context.Response.Body.FlushAsync();
            try { await Task.Delay(Timeout.Infinite, context.RequestAborted); }
            catch (OperationCanceledException) { }
        };
        using var client = Client(ServerCertificatePin.Thumbprint(_certificate), TimeSpan.FromMilliseconds(300));

        Assert.Equal(ServerMapProblem.Unreachable, (await client.HelloAsync().WaitAsync(TimeSpan.FromSeconds(10))).Problem);
        Assert.Equal(ServerMapProblem.Unreachable, (await client.ListAsync().WaitAsync(TimeSpan.FromSeconds(10))).Problem);
        Assert.Equal(ServerMapProblem.Unreachable, (await client.ClientsAsync(null).WaitAsync(TimeSpan.FromSeconds(10))).Problem);
    }
}
