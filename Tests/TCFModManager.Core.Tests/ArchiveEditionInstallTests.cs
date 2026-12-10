using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

//
// OPEN-84 stages 2-3: an archive with several editions installs the one picked, remembers it, and
// reuses it; with no one to ask it is refused as before.
//
public class ArchiveEditionInstallTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "tcfmm-edition-install-" + Guid.NewGuid().ToString("N"));
    private readonly string _install;
    private readonly int _id = 970_000 + Random.Shared.Next(0, 10_000);
    private readonly ModInstallManifestService _manifest;
    private readonly ModInstallService _service;

    public ArchiveEditionInstallTests()
    {
        _install = Path.Combine(_root, "install");
        Directory.CreateDirectory(Path.Combine(_install, "SPT"));
        File.WriteAllText(Path.Combine(_install, "EscapeFromTarkov.exe"), "game");
        File.WriteAllText(Path.Combine(_install, "SPT", "SPT.Server.exe"), "server");

        _manifest = new ModInstallManifestService(Path.Combine(_root, "installedMods.json"));
        _service = new ModInstallService(new ModDownloadService(new HttpClient(new NoDownloads())), _manifest);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private sealed class NoDownloads : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            throw new InvalidOperationException("nothing should be downloaded");
    }

    private string LiveRaid(string name, params string[] editions)
    {
        var archive = Path.Combine(_root, name);
        var entries = new List<(string, string)> { ("INSTALL.md", "read me") };
        foreach (var edition in editions)
        {
            entries.Add(($"{edition}/BepInEx/plugins/LiveRaid/LiveRaid.dll", edition));
            entries.Add(($"{edition}/SPT/user/mods/LiveRaid/package.json", edition));
        }

        File.WriteAllBytes(archive, ArchiveFileTests.Zip([.. entries]));
        return archive;
    }

    private InstallTarget Target => new(_id, false, "LiveRaid", null, null, null);

    private string Placed => File.ReadAllText(Path.Combine(_install, "BepInEx", "plugins", "LiveRaid", "LiveRaid.dll"));

    [Fact]
    public async Task With_no_one_to_ask_it_is_refused_naming_the_editions()
    {
        var problem = await Assert.ThrowsAsync<ModInstallException>(() => _service.InstallAsync(
            Target, new ModVersion { Id = 1, Version = "1.4.16" }, _install, downloadedArchive: LiveRaid("a.zip", "Single", "Online")));

        Assert.Equal(ModInstallFailure.SeveralEditions, problem.Reason);
        Assert.Equal(["Online", "Single"], problem.Editions);
        Assert.Null(problem.Edition);
        Assert.False(Directory.Exists(Path.Combine(_install, "BepInEx")));
    }

    [Fact]
    public async Task The_picked_edition_is_installed_and_recorded()
    {
        EditionQuestion? asked = null;

        var result = await _service.InstallAsync(
            Target, new ModVersion { Id = 1, Version = "1.4.16" }, _install,
            downloadedArchive: LiveRaid("a.zip", "Single", "Online"),
            chooseEdition: (q, _) => { asked = q; return Task.FromResult<string?>("single"); });

        Assert.Equal(["Online", "Single"], asked!.Editions);
        Assert.Null(asked.Current);
        Assert.Equal("Single", result.Record.Edition);
        Assert.Equal("Single", Placed);
        Assert.Contains("SPT/user/mods/LiveRaid/package.json", result.Record.Files);
        Assert.DoesNotContain(result.Record.Files, f => f.StartsWith("Single/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_update_reuses_the_stored_edition_without_asking()
    {
        await _service.InstallAsync(Target, new ModVersion { Id = 1, Version = "1.4.16" }, _install,
            downloadedArchive: LiveRaid("a.zip", "Single", "Online"),
            chooseEdition: (_, _) => Task.FromResult<string?>("Online"));

        var result = await _service.InstallAsync(Target, new ModVersion { Id = 2, Version = "1.4.17" }, _install,
            downloadedArchive: LiveRaid("b.zip", "Single", "Online"));

        Assert.Equal("Online", result.Record.Edition);
        Assert.Equal("Online", Placed);
    }

    [Fact]
    public async Task A_list_entry_edition_is_used_without_asking()
    {
        var result = await _service.InstallAsync(Target with { Edition = "Single" }, new ModVersion { Id = 1, Version = "1.4.16" }, _install,
            downloadedArchive: LiveRaid("a.zip", "Single", "Online"));

        Assert.Equal("Single", result.Record.Edition);
    }

    [Fact]
    public async Task Changing_edition_asks_with_the_current_one_and_replaces_its_files()
    {
        await _service.InstallAsync(Target, new ModVersion { Id = 1, Version = "1.4.16" }, _install,
            downloadedArchive: LiveRaid("a.zip", "Single", "Online"),
            chooseEdition: (_, _) => Task.FromResult<string?>("Single"));

        EditionQuestion? asked = null;
        var result = await _service.InstallAsync(Target with { ChangeEdition = true }, new ModVersion { Id = 1, Version = "1.4.16" }, _install,
            downloadedArchive: LiveRaid("b.zip", "Single", "Online"),
            chooseEdition: (q, _) => { asked = q; return Task.FromResult<string?>("Online"); });

        Assert.Equal("Single", asked!.Current);
        Assert.Equal("Online", result.Record.Edition);
        Assert.Equal("Online", Placed);
    }

    [Fact]
    public async Task An_edition_that_disappeared_is_asked_about_again_or_refused()
    {
        await _service.InstallAsync(Target, new ModVersion { Id = 1, Version = "1.4.16" }, _install,
            downloadedArchive: LiveRaid("a.zip", "Single", "Online"),
            chooseEdition: (_, _) => Task.FromResult<string?>("Single"));

        var renamed = LiveRaid("b.zip", "Solo", "Online");

        var problem = await Assert.ThrowsAsync<ModInstallException>(() => _service.InstallAsync(
            Target, new ModVersion { Id = 2, Version = "1.5.0" }, _install, downloadedArchive: renamed));
        Assert.Equal(ModInstallFailure.SeveralEditions, problem.Reason);
        Assert.Equal("Single", problem.Edition);

        EditionQuestion? asked = null;
        var result = await _service.InstallAsync(Target, new ModVersion { Id = 2, Version = "1.5.0" }, _install,
            downloadedArchive: renamed,
            chooseEdition: (q, _) => { asked = q; return Task.FromResult<string?>("Solo"); });

        Assert.Equal("Single", asked!.Missing);
        Assert.Equal("Solo", result.Record.Edition);
    }

    [Fact]
    public async Task Cancelling_the_question_installs_nothing()
    {
        using var cancel = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _service.InstallAsync(
            Target, new ModVersion { Id = 1, Version = "1.4.16" }, _install, ct: cancel.Token,
            downloadedArchive: LiveRaid("a.zip", "Single", "Online"),
            chooseEdition: (_, _) => { cancel.Cancel(); return Task.FromResult<string?>(null); }));

        Assert.Null(_manifest.Load().Find(_id, isAddon: false));
        Assert.False(Directory.Exists(Path.Combine(_install, "BepInEx")));
    }

    [Fact]
    public void Plan_follows_the_named_edition_and_refuses_without_one()
    {
        ArchiveFileEntry[] entries =
        [
            new("LiveRaid/INSTALL.md", 1),
            new("LiveRaid/Single/BepInEx/plugins/LiveRaid/LiveRaid.dll", 10),
            new("LiveRaid/Online/BepInEx/plugins/LiveRaid/LiveRaid.dll", 20),
            new("LiveRaid/Online/user/mods/LiveRaid/package.json", 5),
        ];

        Assert.False(ArchiveLayout.Plan(entries, "SPT").Recognised);

        var plan = ArchiveLayout.Plan(entries, "SPT", "online");
        Assert.True(plan.Recognised);
        Assert.Equal("Online", plan.Edition);
        Assert.Equal(
            ["BepInEx/plugins/LiveRaid/LiveRaid.dll", "SPT/user/mods/LiveRaid/package.json"],
            plan.Files.Select(f => f.Path).Order(StringComparer.Ordinal));
        Assert.Equal(20, plan.Files.Single(f => f.Path.EndsWith(".dll", StringComparison.Ordinal)).Size);

        Assert.False(ArchiveLayout.Plan(entries, "SPT", "Coop").Recognised);
    }

    [Theory]
    [InlineData(true, null, "Online")]
    [InlineData(false, null, "Single")]
    [InlineData(true, "Online", "Single")]
    [InlineData(false, "Single", "Online")]
    public void Preselection_follows_fika_and_never_picks_the_current_one(bool fika, string? current, string expected) =>
        Assert.Equal(expected, ArchiveLayout.PreselectEdition(["Online", "Single"], fika, current));

    [Fact]
    public void A_list_file_carries_the_edition()
    {
        var list = new ModList
        {
            Id = Guid.NewGuid(),
            Name = "LiveRaid co-op",
            CreatedAt = DateTimeOffset.UnixEpoch,
            Entries = [new ModListEntry { Name = "LiveRaid", ModId = 3253, Version = "1.4.16", Edition = "Online" }],
        };

        var read = ModListFile.Read(ModListFile.Write(list));

        Assert.True(read.Succeeded);
        Assert.Equal("Online", Assert.Single(read.List!.Entries).Edition);
        Assert.DoesNotContain("\"Edition\"", ModListFile.Write(new ModList { Id = Guid.NewGuid(), Name = "x", CreatedAt = DateTimeOffset.UnixEpoch, Entries = [new ModListEntry { Name = "A", ModId = 1 }] }));
    }

    [Fact]
    public void Preselection_is_none_when_no_name_says_which() =>
        Assert.Null(ArchiveLayout.PreselectEdition(["Lite", "Full"], fikaInstalled: true));
}
