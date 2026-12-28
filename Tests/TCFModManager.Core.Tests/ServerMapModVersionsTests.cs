using System.Reflection;
using TCFModManager.Core.ServerMap;
using Xunit;

namespace TCFModManager.Core.Tests;

public class ServerMapModVersionsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "smv-" + Guid.NewGuid().ToString("N"));

    public ServerMapModVersionsTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // Any real .NET assembly stands in for the mod's: what matters is that its version is read back.
    private static string SomeAssembly => typeof(ServerMapModVersions).Assembly.Location;

    private static string ExpectedVersion
    {
        get
        {
            var informational = typeof(ServerMapModVersions).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
            var plus = informational.IndexOf('+');
            return plus >= 0 ? informational[..plus] : informational;
        }
    }

    private string Place(params string[] segments)
    {
        var path = Path.Combine([_root, .. segments]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.Copy(SomeAssembly, path);
        return path;
    }

    [Theory]
    [InlineData("0.1.0", "0.2.0", true)]
    [InlineData("0.2.0", "0.2.1", true)]
    [InlineData("0.2.0", "1.0.0", true)]
    [InlineData("0.2.0", "0.2.0", false)]
    [InlineData("0.3.0", "0.2.0", false)]
    [InlineData(null, "0.2.0", false)]
    [InlineData("0.2.0", null, false)]
    [InlineData("junk", "0.2.0", false)]
    public void IsBehind_only_claims_a_newer_release_it_can_read(string? installed, string? latest, bool behind) =>
        Assert.Equal(behind, ServerMapModVersions.IsBehind(installed, latest));

    [Theory]
    [InlineData("1.3.0", "0.3.0")]
    [InlineData("1.3.1", "0.3.1")]
    [InlineData("1.3.1+887c513", "0.3.1")]
    [InlineData("0.2.1", "0.2.1")]
    [InlineData("0.4.0+887c513", "0.4.0")]
    [InlineData("1.3.2", "1.3.2")]
    [InlineData("2.0.0", "2.0.0")]
    [InlineData(null, null)]
    public void PublishedAs_gives_the_number_the_release_went_out_under(string? stamped, string? published) =>
        Assert.Equal(published, ServerMapModVersions.PublishedAs(stamped));

    [Theory]
    [InlineData("1.3.0")]
    [InlineData("1.3.1")]
    [InlineData("0.2.1")]
    public void Every_published_release_is_behind_040(string stamped) =>
        Assert.True(ServerMapModVersions.IsBehind(ServerMapModVersions.PublishedAs(stamped), "0.4.0"));

    [Fact]
    public void VersionOf_reads_the_informational_version_without_the_commit()
    {
        Assert.Equal(ExpectedVersion, ServerMapModVersions.VersionOf(SomeAssembly));
    }

    [Fact]
    public void VersionOf_a_file_that_is_not_an_assembly_is_null()
    {
        var path = Path.Combine(_root, "not.dll");
        File.WriteAllText(path, "not a dll");

        Assert.Null(ServerMapModVersions.VersionOf(path));
        Assert.Null(ServerMapModVersions.VersionOf(Path.Combine(_root, "missing.dll")));
    }

    [Fact]
    public void Nothing_installed_is_null()
    {
        Assert.Null(ServerMapModVersions.FindInstalled(_root, appDirectory: _root));
    }

    // SPT 4.1: the app in <root>\TCFModManager, the server in <root>\SPT_Runtime.
    [Fact]
    public void The_payload_and_the_41_stub_are_found_from_the_apps_own_folder()
    {
        var payload = Place("TCFModManager", "ServerMap", "payload", ServerMapAddon.PayloadFileName);
        var stub = Place("SPT_Runtime", "user", "mods", ServerMapAddon.StubFolderName, ServerMapAddon.StubFileName);
        var app = Path.Combine(_root, "TCFModManager");

        var found = ServerMapModVersions.FindInstalled(sptInstallPath: null, appDirectory: app)!;

        Assert.Equal(payload, found.PayloadPath);
        Assert.Equal(ExpectedVersion, found.PayloadVersion);
        Assert.Equal(stub, found.StubPath);
        Assert.Equal(ExpectedVersion, found.StubVersion);
        Assert.False(found.StubBehindPayload);
    }

    // SPT 4.0.13: the server in <root>\SPT, found from the configured install folder.
    [Fact]
    public void The_40_stub_is_found_from_the_configured_install()
    {
        Place("TCFModManager", "ServerMap", "payload", ServerMapAddon.PayloadFileName);
        var stub = Place("SPT", "user", "mods", ServerMapAddon.StubFolderName, ServerMapAddon.StubFileName);

        var found = ServerMapModVersions.FindInstalled(sptInstallPath: _root, appDirectory: Path.Combine(_root, "elsewhere"))!;

        Assert.Equal(stub, found.StubPath);
    }

    [Fact]
    public void A_payload_without_a_stub_still_reports_the_payload()
    {
        Place("TCFModManager", "ServerMap", "payload", ServerMapAddon.PayloadFileName);

        var found = ServerMapModVersions.FindInstalled(_root, appDirectory: _root)!;

        Assert.Null(found.StubPath);
        Assert.Null(found.StubVersion);
        Assert.False(found.StubBehindPayload);
    }

    [Fact]
    public void A_stub_older_than_its_payload_is_flagged()
    {
        var mod = new InstalledServerMapMod { PayloadPath = "p", PayloadVersion = "0.2.0", StubPath = "s", StubVersion = "0.1.0" };

        Assert.True(mod.StubBehindPayload);
    }
}
