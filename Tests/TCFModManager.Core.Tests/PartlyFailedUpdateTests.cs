using System.Net;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

public class PartlyFailedUpdateTests : IDisposable
{
    private const string A = "BepInEx/plugins/Mod/a.dll";
    private const string B = "BepInEx/plugins/Mod/held/b.dll";
    private const string Old = "BepInEx/plugins/Mod/held/old.dll";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "tcfmm-partly-" + Guid.NewGuid().ToString("N"));
    private readonly string _install;
    private readonly ModInstallManifestService _manifest;
    private readonly ConfigCarryOver _carry;
    private readonly InstallTarget _mod = new(887_001, false, "Mod", null, null, null);

    public PartlyFailedUpdateTests()
    {
        _install = Path.Combine(_root, "install");
        Write("EscapeFromTarkov.exe", "game");
        Write("SPT/SPT.Server.exe", "server");
        _manifest = new ModInstallManifestService(Path.Combine(_root, "installedMods.json"));
        _carry = new ConfigCarryOver(new ConfigBaselineStore(Path.Combine(_root, "baselines")), Path.Combine(_root, "legacy"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string Full(string relative) => Path.Combine(_install, relative.Replace('/', Path.DirectorySeparatorChar));

    private void Write(string relative, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full(relative))!);
        File.WriteAllText(Full(relative), content);
    }

    private sealed class Archive(byte[] body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
    }

    private Task<ModInstallResult> Install(string version, params (string, string)[] files) =>
        new ModInstallService(new ModDownloadService(new HttpClient(new Archive(ArchiveFileTests.Zip(files)))), _manifest,
                configCarryOver: _carry, removedMods: new RemovedMods(() => RemovedModsRetention.UntilCleared))
            .InstallAsync(_mod, new ModVersion { Id = 1, Version = version, Link = "https://example.test/a" }, _install);

    private InstalledModRecord Record => _manifest.Load().Find(_mod.Id, false)!;

    private sealed class Held : IDisposable
    {
        private readonly List<FileStream> _open = [];
        private readonly string? _folder;

        public Held(params string[] files)
        {
            if (OperatingSystem.IsWindows())
            {
                _open.AddRange(files.Select(f => new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.Read)));
                return;
            }

            _folder = Path.GetDirectoryName(files[0])!;
            File.SetUnixFileMode(_folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        public void Dispose()
        {
            foreach (var stream in _open) stream.Dispose();
            if (_folder is not null && !OperatingSystem.IsWindows())
                File.SetUnixFileMode(_folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private async Task UpdateWhileHeld()
    {
        await Install("1.0.0", (A, "a1"), (B, "b1"), (Old, "old1"));
        using var held = new Held(Full(B), Full(Old));
        var failure = await Assert.ThrowsAsync<ModInstallException>(() => Install("2.0.0", (A, "a2"), (B, "b2")));
        Assert.Equal(ModInstallFailure.PartlyInstalled, failure.Reason);
    }

    [Fact]
    public async Task Old_files_that_stayed_are_still_the_mods()
    {
        await UpdateWhileHeld();

        Assert.Equal("b1", File.ReadAllText(Full(B)));
        Assert.Equal([A, B, Old], Record.Files.Order());
        Assert.True(Record.Incomplete);
        Assert.Equal("2.0.0", Record.Version);
        Assert.All(Record.Files, f => Assert.True(Record.FingerprintFor(f)!.Matches(Full(f)), f));
    }

    [Fact]
    public async Task Installing_again_puts_it_right()
    {
        await UpdateWhileHeld();
        await Install("2.0.0", (A, "a2"), (B, "b2"));

        Assert.Equal([A, B], Record.Files.Order());
        Assert.False(Record.Incomplete);
        Assert.Empty(Record.Overwrote);
        Assert.Equal("b2", File.ReadAllText(Full(B)));
        Assert.False(File.Exists(Full(Old)));
    }

    [Fact]
    public async Task Removing_it_afterwards_takes_every_file()
    {
        await UpdateWhileHeld();
        var removed = await new ModInstallService(new ModDownloadService(new HttpClient()), _manifest,
            configCarryOver: _carry, removedMods: new RemovedMods(() => RemovedModsRetention.UntilCleared)).UninstallAsync(_install, Record);

        Assert.Empty(removed.FailedFiles);
        Assert.False(File.Exists(Full(A)) || File.Exists(Full(B)) || File.Exists(Full(Old)));
    }

    private const string Config = "SPT/user/mods/Mod/config/config.json";
    private const string ServerDll = "SPT/user/mods/Mod/held/mod.dll";
    private const string OldDefaults = """{ "a": 1, "b": 1 }""";
    private const string NewDefaults = """{ "a": 1, "b": 2, "c": 3 }""";

    private string Settings()
    {
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Full(Config)))!;
        return $"a={json["a"]} b={json["b"]} c={json["c"]}";
    }

    private async Task<ModInstallException> UpdateWithAnEditedConfig(string stuck, params (string, string)[] update)
    {
        await Install("1.0.0", (Config, OldDefaults), (ServerDll, "old"), (B, "old"));
        Write(Config, """{ "a": 99, "b": 1 }""");
        using var held = new Held(Full(stuck));
        return await Assert.ThrowsAsync<ModInstallException>(() => Install("2.0.0", update));
    }

    [Theory]
    [InlineData(ServerDll)]
    [InlineData(B)]
    public async Task An_edited_setting_is_carried_over_when_another_file_stops_the_update(string stuck)
    {
        (string, string)[] update = [(Config, NewDefaults), (stuck, "new")];
        await UpdateWithAnEditedConfig(stuck, update);

        Assert.Equal("a=99 b=2 c=3", Settings());
        Assert.Contains(Config, Record.Files);
        Assert.True(Record.FingerprintFor(Config)!.Matches(Full(Config)));

        await Install("2.0.0", update);

        Assert.Equal("a=99 b=2 c=3", Settings());
        Assert.False(Record.Incomplete);
    }

    [Fact]
    public async Task A_config_that_is_itself_stuck_keeps_the_edit()
    {
        (string, string)[] update = [(Config, NewDefaults), (ServerDll, "new")];
        await UpdateWithAnEditedConfig(Config, update);

        Assert.Equal("""{ "a": 99, "b": 1 }""", File.ReadAllText(Full(Config)));
        Assert.Contains(Config, Record.Files);
        Assert.Null(_carry.Baselines.Find(_mod.Id, false, "2.0.0", Config));

        await Install("2.0.0", update);

        Assert.StartsWith("a=99 ", Settings());
    }

    [Fact]
    public async Task The_failure_names_the_folder_the_config_copies_are_in()
    {
        var failure = await UpdateWithAnEditedConfig(ServerDll, (Config, NewDefaults), (ServerDll, "new"));

        Assert.Equal("""{ "a": 99, "b": 1 }""",
            File.ReadAllText(Path.Combine(failure.ConfigsFolder!, Config.Replace('/', Path.DirectorySeparatorChar))));
    }

    [Fact]
    public async Task A_mod_without_configs_names_no_folder()
    {
        await Install("1.0.0", (B, "b1"));
        using var held = new Held(Full(B));

        Assert.Null((await Assert.ThrowsAsync<ModInstallException>(() => Install("2.0.0", (B, "b2")))).ConfigsFolder);
    }
}
