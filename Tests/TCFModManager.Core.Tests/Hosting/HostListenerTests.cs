using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using TCFModManager.Core.Models;
using TCFModManager.Core.ServerMap;
using TCFModManager.Core.ServerMap.Hosting;
using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests.Hosting;

// The app's own client against the app's own listener, over real connections, with SPT's server beside it.
[Collection("Server map host")]
public class HostListenerTests : IAsyncLifetime
{
    private const string ProfileId = "6ac8acae28793133fcefe63e";
    private const string Me = "11111111-1111-1111-1111-111111111111";

    private readonly TempDirectory _root = new();
    private readonly string _map;
    private readonly string _profiles;
    private readonly int _sptPort = FreePair();

    private X509Certificate2 _certificate = null!;
    private WebApplication? _spt;
    private ServerMapListener? _app;

    public HostListenerTests()
    {
        _map = Directory.CreateDirectory(_root.File("map")).FullName;
        _profiles = Directory.CreateDirectory(Path.Combine(_root.Path, "user", "profiles")).FullName;
    }

    public async Task InitializeAsync()
    {
        WritePem(_root.Path);
        _certificate = SptCertificate.Load(_root.Path)!;
        _spt = await StartSptAsync(_sptPort, _certificate);
    }

    public async Task DisposeAsync()
    {
        if (_app is not null) await _app.DisposeAsync();
        if (_spt is not null) await _spt.DisposeAsync();
        _root.Dispose();
    }

    private async Task ShareAsync(int? port = null)
    {
        var started = await ServerMapListener.StartAsync(new ServerMapHost(_map, _profiles, "4.1.6"), port ?? _sptPort + 1, _certificate);
        Assert.Equal(ListenProblem.None, started.Problem);
        _app = started.Listener;
    }

    private ServerMapEndpoint Endpoint(bool key = true, int? appPort = null) =>
        new("127.0.0.1", _sptPort, ServerCertificatePin.Thumbprint(_certificate), key ? HostKey.Current(_map) : null, appPort);

    private static async Task<T> With<T>(ServerMapEndpoint endpoint, Func<ServerMapClient, Task<T>> ask)
    {
        using var client = ServerMapClient.TryCreate(endpoint)!;
        return await ask(client);
    }

    [Fact]
    public async Task APlayerFindsTheHostsAppFromSptsPortAlone()
    {
        await ShareAsync();

        var probe = await With(new ServerMapEndpoint("127.0.0.1", _sptPort), c => c.HelloAsync());

        Assert.True(probe.Found);
        Assert.True(probe.Hello!.IsApp);
        Assert.Equal("4.1.6", probe.Hello.SptVersion);
        Assert.True(probe.PinnedOnThisConnection);
        Assert.Equal(ServerCertificatePin.Thumbprint(_certificate), probe.ActualThumbprint);
    }

    [Fact]
    public async Task EverythingAPlayerAsksForComesFromTheApp()
    {
        var list = new ModList { Id = Guid.NewGuid(), Name = "Fika night", CreatedAt = DateTimeOffset.UnixEpoch, Revision = 3 };
        ModListFile.Save(list, Path.Combine(_map, ServedModList.PreferredFileName));
        ServerMapProfilePlaylists.TryPublish(_map, new Dictionary<string, string> { [ProfileId] = "Fika night" });
        await ShareAsync();

        var fetched = await With(Endpoint(), c => c.ListAsync());
        var rules = await With(Endpoint(), c => c.ProfileRulesAsync(Me));
        var map = await With(Endpoint(), c => c.ClientsAsync(Me));
        var profile = await With(Endpoint(), c => c.ProfileAsync(ProfileId, null, Me));
        var claim = await With(Endpoint(), c => c.ClaimAsync(Me, ProfileId));

        Assert.Equal("Fika night", fetched.List!.Name);
        Assert.Equal($"127.0.0.1:{_sptPort}", fetched.List.Source);
        Assert.Equal("Fika night", rules.Rules!.PlaylistOf(ProfileId));
        Assert.Equal(ServerMapProblem.None, map.Problem);
        Assert.Equal(ServerMapProfileState.Missing, profile.State);
        Assert.Equal(ServerMapClaimRefusal.NoSuchProfile, claim.Refusal);
    }

    [Fact]
    public async Task TheKeyIsAskedForAndChecked()
    {
        await ShareAsync();

        Assert.Equal(ServerMapProblem.KeyRequired, (await With(Endpoint(key: false), c => c.ProfileRulesAsync(Me))).Problem);
        Assert.Equal(ServerMapProblem.KeyRejected,
            (await With(Endpoint() with { SharedKey = "AAAA-BBBB" }, c => c.ProfileRulesAsync(Me))).Problem);
    }

    [Fact]
    public async Task AHostWhoPickedAnotherPortIsFoundThere()
    {
        var other = FreePair();
        while (other == _sptPort + 1) other = FreePair();
        await ShareAsync(other);

        Assert.Equal(ServerMapProblem.NotServerMap, (await With(Endpoint(), c => c.HelloAsync())).Problem);
        Assert.True((await With(Endpoint(appPort: other), c => c.HelloAsync())).Found);
    }

    [Fact]
    public async Task AnAppThatClosesIsReportedAndFoundAgainOnceItOpens()
    {
        await ShareAsync();
        Assert.True((await With(Endpoint(), c => c.HelloAsync())).Found);

        await _app!.DisposeAsync();
        _app = null;
        Assert.Equal(ServerMapProblem.Unreachable, (await With(Endpoint(), c => c.ProfileRulesAsync(Me))).Problem);
        Assert.Equal(ServerMapProblem.NotServerMap, (await With(Endpoint(), c => c.HelloAsync())).Problem);

        await ShareAsync();
        Assert.True((await With(Endpoint(), c => c.ProfileRulesAsync(Me))).Succeeded);
    }

    [Fact]
    public async Task APortSomethingElseUsesIsSaid()
    {
        var started = await ServerMapListener.StartAsync(new ServerMapHost(_map, _profiles), _sptPort, _certificate);

        Assert.Null(started.Listener);
        Assert.Equal(ListenProblem.PortInUse, started.Problem);
    }

    [Fact]
    public async Task ABodyOverTheLimitIsRefused()
    {
        await ShareAsync();
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false, ServerCertificateCustomValidationCallback = (_, _, _, _) => true });
        http.DefaultRequestHeaders.Add(HostKey.HeaderName, HostKey.Current(_map));
        http.DefaultRequestHeaders.ExpectContinue = true;

        using var response = await http.PostAsync($"https://127.0.0.1:{_app!.Port}/tcfservermap/report", new ByteArrayContent(new byte[ServerMapHost.MaxBodyBytes + 100]));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public void Spt40KeepsItsCertificateInAPfx()
    {
        using var old = new TempDirectory();
        var certs = Directory.CreateDirectory(Path.Combine(old.Path, "user", "certs")).FullName;
        using var made = Make();
        File.WriteAllBytes(Path.Combine(certs, "certificate.pfx"), made.Export(X509ContentType.Pfx));

        using var read = SptCertificate.Load(old.Path);

        Assert.Equal(made.Thumbprint, read!.Thumbprint);
        Assert.True(read.HasPrivateKey);
        Assert.Null(SptCertificate.Load(_map));
    }

    private static X509Certificate2 Make()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost, O=spt-csharp", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(99));
    }

    private static void WritePem(string serverDirectory)
    {
        var certs = Directory.CreateDirectory(Path.Combine(serverDirectory, "user", "certs")).FullName;
        using var made = Make();
        using var key = made.GetRSAPrivateKey()!;
        File.WriteAllText(Path.Combine(certs, "server.crt"), made.ExportCertificatePem());
        File.WriteAllText(Path.Combine(certs, "server.key"), key.ExportPkcs8PrivateKeyPem());
    }

    // SPT with no Server Map addon: up, and nothing at our routes.
    private static async Task<WebApplication> StartSptAsync(int port, X509Certificate2 certificate)
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrelCore().UseKestrelHttpsConfiguration()
            .ConfigureKestrel(o => o.ListenAnyIP(port, l => l.UseHttps(certificate)));
        var app = builder.Build();
        app.Run(context =>
        {
            context.Response.StatusCode = 404;
            return Task.CompletedTask;
        });
        await app.StartAsync();
        return app;
    }

    // A free port with a free one after it.
    private static int FreePair()
    {
        while (true)
        {
            using var first = new TcpListener(IPAddress.Loopback, 0);
            first.Start();
            var port = ((IPEndPoint)first.LocalEndpoint).Port;
            if (port >= 65535) continue;
            try
            {
                using var second = new TcpListener(IPAddress.Loopback, port + 1);
                second.Start();
                return port;
            }
            catch (SocketException)
            {
            }
        }
    }
}
