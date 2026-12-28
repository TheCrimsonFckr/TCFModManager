using System.Net;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

// OPEN-103 S19: when an update's old version is let go, and what happens to files the user changed.
public class UpdateOldVersionTests : IDisposable
{
    private const string A = "BepInEx/plugins/Mod/a.dll";
    private const string B = "BepInEx/plugins/Mod/held/b.dll";
    private const string Notes = "BepInEx/plugins/Mod/notes.txt";
    private const string Config = "SPT/user/mods/Mod/config/old.json";
    private const string ServerDll = "SPT/user/mods/Mod/mod.dll";
    private const string Newer = "BepInEx/plugins/Mod/newer/n.dll";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "tcfmm-oldversion-" + Guid.NewGuid().ToString("N"));
    private readonly string _install;
    private readonly ModInstallManifestService _manifest;
    private readonly ConfigCarryOver _carry;
    private readonly InstallTarget _mod = new(887_101, false, "Mod", null, null, null);
    private RemovedModsRetention _retention = RemovedModsRetention.DeleteStraightAway;

    public UpdateOldVersionTests()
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

    private string Read(string relative) => File.ReadAllText(Full(relative));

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

    private ModInstallService Service(byte[]? archive = null) =>
        new(new ModDownloadService(new HttpClient(new Archive(archive ?? []))), _manifest,
            configCarryOver: _carry, removedMods: new RemovedMods(() => _retention));

    private Task<ModInstallResult> Install(string version, params (string, string)[] files) =>
        Service(ArchiveFileTests.Zip(files))
            .InstallAsync(_mod, new ModVersion { Id = 1, Version = version, Link = "https://example.test/a" }, _install);

    private InstalledModRecord Record => _manifest.Load().Find(_mod.Id, false)!;

    private List<(string Folder, RemovalLog Log)> Held => RemovedMods.List(_install);

    // Files that can't be moved or written over: open on Windows, in a read-only folder elsewhere.
    private sealed class Stuck : IDisposable
    {
        private readonly FileStream? _open;
        private readonly string _folder;

        public Stuck(string file)
        {
            _folder = Path.GetDirectoryName(file)!;
            if (OperatingSystem.IsWindows()) _open = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            else File.SetUnixFileMode(_folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        public void Dispose()
        {
            _open?.Dispose();
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(_folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private async Task FailedUpdate()
    {
        await Install("1.0.0", (A, "a1"), (B, "b1"));
        using var stuck = new Stuck(Full(B));
        await Assert.ThrowsAsync<ModInstallException>(() => Install("2.0.0", (A, "a2"), (B, "b2")));
    }

    // ---- Delete straight away ----

    [Fact]
    public async Task DeleteStraightAway_KeepsTheOldVersionWhenTheUpdateFails()
    {
        await FailedUpdate();

        Assert.True(Record.Incomplete);
        var held = RemovedMods.LatestReplaced(_install, _mod.Id, false, Record.Version);
        Assert.NotNull(held);
        Assert.Equal("1.0.0", held.Value.Log.Record!.Version);
    }

    [Theory]
    [InlineData(RemovedModsRetention.DeleteStraightAway)]
    [InlineData(RemovedModsRetention.FourteenDays)]
    public async Task GoingBackAfterAFailedUpdate_BringsTheWholeOldVersionBack(RemovedModsRetention retention)
    {
        _retention = retention;
        await FailedUpdate();
        var held = RemovedMods.LatestReplaced(_install, _mod.Id, false, Record.Version);
        Assert.NotNull(held);

        var back = Service().RevertUpdate(_install, Record, held.Value.Folder);

        Assert.True(back.Ran);
        Assert.Empty(back.Blocked);
        Assert.Equal(("a1", "b1"), (Read(A), Read(B)));
        Assert.Equal(("1.0.0", false), (Record.Version, Record.Incomplete));
        Assert.All(Record.Files, f => Assert.True(Record.FingerprintFor(f)!.Matches(Full(f)), f));
    }

    // ---- Which version is offered ----

    [Fact]
    public async Task AfterAFailedUpdateAndALaterOne_TheLastWholeVersionIsOffered()
    {
        _retention = RemovedModsRetention.UntilCleared;
        await FailedUpdate();
        DropCopiesOfFilesThatStayed();
        await Install("3.0.0", (A, "a3"), (B, "b3"));

        Assert.Equal("1.0.0", RemovedMods.LatestReplaced(_install, _mod.Id, false, "3.0.0")!.Value.Log.Record!.Version);
        var back = GoBack();

        Assert.Empty(back.Blocked.Concat(back.NotSwapped));
        Assert.Equal(("a1", "b1"), (Read(A), Read(B)));
        AssertWhole("1.0.0");
    }

    [Fact]
    public async Task OfTwoWholeVersions_TheNewestIsOffered()
    {
        _retention = RemovedModsRetention.UntilCleared;
        await Install("1.0.0", (A, "a1"));
        await Install("2.0.0", (A, "a2"));
        await Install("3.0.0", (A, "a3"));

        Assert.Equal("2.0.0", RemovedMods.LatestReplaced(_install, _mod.Id, false, "3.0.0")!.Value.Log.Record!.Version);
    }

    [Fact]
    public async Task WithNoWholeVersionHeld_ThePartlyInstalledOneIsStillOffered()
    {
        _retention = RemovedModsRetention.UntilCleared;
        await FailedUpdate();
        await Install("3.0.0", (A, "a3"), (B, "b3"));
        foreach (var held in Held.Where(h => h.Log.Record!.Version == "1.0.0")) Directory.Delete(held.Folder, recursive: true);

        Assert.Equal("2.0.0", RemovedMods.LatestReplaced(_install, _mod.Id, false, "3.0.0")!.Value.Log.Record!.Version);
    }

    // ---- Going back with a file stuck, then or now ----

    private UndoResult GoBack() =>
        Service().RevertUpdate(_install, Record, RemovedMods.LatestReplaced(_install, _mod.Id, false, Record.Version)!.Value.Folder);

    private void DropCopiesOfFilesThatStayed()
    {
        foreach (var (folder, log) in Held)
        {
            foreach (var entry in log.Entries.Where(e => e.Outcome == RemovalOutcome.Failed))
                File.Delete(Path.Combine(folder, RemovedMods.FilesFolder, entry.Path));
        }
    }

    private void AssertWhole(string version)
    {
        Assert.Equal((version, false), (Record.Version, Record.Incomplete));
        Assert.All(Record.Files, f => Assert.True(Record.FingerprintFor(f)!.Matches(Full(f)), f));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task GoingBackAfterARetriedUpdate_BringsBackTheFileThatWasStuck(int failures)
    {
        _retention = RemovedModsRetention.UntilCleared;
        await Install("1.0.0", (A, "a1"), (B, "b1"));
        using (new Stuck(Full(B)))
        {
            for (var i = 0; i < failures; i++)
                await Assert.ThrowsAsync<ModInstallException>(() => Install("2.0.0", (A, "a2"), (B, "b2")));
        }
        DropCopiesOfFilesThatStayed();
        await Install("2.0.0", (A, "a2"), (B, "b2"));

        var back = GoBack();

        Assert.Empty(back.Blocked);
        Assert.Empty(back.NotSwapped);
        Assert.Equal(("a1", "b1"), (Read(A), Read(B)));
        AssertWhole("1.0.0");
    }

    [Fact]
    public async Task GoingBack_NeverTakesAnotherVersionsFileForTheStuckOne()
    {
        _retention = RemovedModsRetention.UntilCleared;
        await FailedUpdate();
        DropCopiesOfFilesThatStayed();
        await Install("2.0.0", (A, "a2"), (B, "b2"));
        var stuck = Path.Combine(Held.Single(h => h.Log.Record!.Version == "2.0.0").Folder, RemovedMods.FilesFolder, B);
        File.Copy(Full(B), stuck, overwrite: true);
        File.SetLastWriteTimeUtc(stuck, new DateTime(Held.Single(h => h.Log.Record!.Version == "1.0.0").Log.Record!.FingerprintFor(B)!.WrittenUtcTicks!.Value, DateTimeKind.Utc));

        Assert.Equal([B], GoBack().NotSwapped);

        Assert.False(File.Exists(Full(B)));
        Assert.True(Record.Incomplete);
    }

    [Fact]
    public async Task GoingBackAfterARetriedUpdate_BringsBackAStuckFileTheNewVersionDropped()
    {
        _retention = RemovedModsRetention.UntilCleared;
        await Install("1.0.0", (A, "a1"), (B, "b1"));
        using (new Stuck(Full(B))) await Install("2.0.0", (A, "a2"));
        DropCopiesOfFilesThatStayed();
        await Install("2.0.0", (A, "a2"));

        Assert.Empty(GoBack().NotSwapped);

        Assert.Equal(("a1", "b1"), (Read(A), Read(B)));
        AssertWhole("1.0.0");
    }

    [Fact]
    public async Task GoingBackAndForwardTwice_KeepsAConfigBothVersionsShare()
    {
        _retention = RemovedModsRetention.UntilCleared;
        const string same = """{ "a": 1 }""";
        await Install("1.0.0", (ServerDll, "s1"), (Config, same));
        using (new Stuck(Full(Config)))
            await Assert.ThrowsAsync<ModInstallException>(() => Install("2.0.0", (ServerDll, "s2"), (Config, same)));
        DropCopiesOfFilesThatStayed();
        await Install("2.0.0", (ServerDll, "s2"), (Config, same));

        foreach (var (version, dll) in new[] { ("1.0.0", "s1"), ("2.0.0", "s2"), ("1.0.0", "s1") })
        {
            var back = GoBack();

            Assert.Empty(back.Blocked.Concat(back.NotSwapped));
            Assert.Equal((dll, same), (Read(ServerDll), Read(Config)));
            AssertWhole(version);
        }
    }

    [Fact]
    public async Task GoingBack_NeverPutsAStuckConfigOverASettingChangedSince()
    {
        _retention = RemovedModsRetention.UntilCleared;
        await Install("1.0.0", (ServerDll, "s1"), (Config, """{ "a": 1 }"""));
        using (new Stuck(Full(Config)))
            await Assert.ThrowsAsync<ModInstallException>(() => Install("2.0.0", (ServerDll, "s2"), (Config, """{ "a": 1, "b": 2 }""")));
        DropCopiesOfFilesThatStayed();
        await Install("2.0.0", (ServerDll, "s2"), (Config, """{ "a": 1, "b": 2 }"""));
        Write(Config, """{ "a": 7, "b": 2 }""");

        var back = GoBack();

        Assert.Empty(back.Blocked.Concat(back.NotSwapped));
        Assert.Equal(("s1", """{ "a": 7, "b": 2 }"""), (Read(ServerDll), Read(Config)));
        Assert.False(Record.Incomplete);
    }

    [Fact]
    public async Task GoingBack_SwapsAOnceStuckFileEvenIfItWasChangedSince()
    {
        _retention = RemovedModsRetention.UntilCleared;
        await Install("1.0.0", (ServerDll, "s1"), (Notes, "n1"));
        using (new Stuck(Full(Notes)))
            await Assert.ThrowsAsync<ModInstallException>(() => Install("2.0.0", (ServerDll, "s2"), (Notes, "n2")));
        DropCopiesOfFilesThatStayed();
        await Install("2.0.0", (ServerDll, "s2"), (Notes, "n2"));
        Write(Notes, "patched by hand");

        var back = GoBack();

        Assert.Empty(back.Blocked.Concat(back.NotSwapped));
        Assert.Equal(("s1", "n1"), (Read(ServerDll), Read(Notes)));
        AssertWhole("1.0.0");
        Assert.Contains(Held, h => File.Exists(Path.Combine(h.Folder, RemovedMods.FilesFolder, Notes))
            && File.ReadAllText(Path.Combine(h.Folder, RemovedMods.FilesFolder, Notes)) == "patched by hand");
    }

    [Fact]
    public async Task GoingBack_LeavesOutAFileTheUserHadDeleted_ThoughANewerVersionHadTheSameOne()
    {
        _retention = RemovedModsRetention.UntilCleared;
        await Install("1.0.0", (A, "a1"), (B, "same"));
        File.Delete(Full(B));
        await Install("2.0.0", (A, "a2"), (B, "same"));
        var one = Held.Single().Folder;
        await Install("3.0.0", (A, "a3"));

        Service().RevertUpdate(_install, Record, one);

        Assert.Equal("a1", Read(A));
        Assert.False(File.Exists(Full(B)));
    }

    [Fact]
    public async Task GoingBack_DoesntMissAConfigTheUserDeleted()
    {
        _retention = RemovedModsRetention.UntilCleared;
        await Install("1.0.0", (ServerDll, "s1"), (Config, """{ "a": 1 }"""));
        await Install("2.0.0", (ServerDll, "s2"), (Config, """{ "a": 1, "b": 2 }"""));
        Write(Config, """{ "a": 7 }""");
        GoBack();
        File.Delete(Full(Config));

        Assert.Empty(GoBack().NotSwapped);
        Assert.Equal(("2.0.0", false), (Record.Version, Record.Incomplete));
    }

    [Fact]
    public async Task GoingBackWithoutTheStuckFilesCopy_SaysSo_AndReadsAsPartlyInstalled()
    {
        _retention = RemovedModsRetention.UntilCleared;
        await FailedUpdate();
        DropCopiesOfFilesThatStayed();
        await Install("2.0.0", (A, "a2"), (B, "b2"));
        RemovedMods.DeleteHeld(_install, Held.Single(h => h.Log.Record!.Version == "2.0.0").Folder);

        Assert.Equal([B], GoBack().NotSwapped);

        Assert.Equal("a1", Read(A));
        Assert.False(File.Exists(Full(B)));
        Assert.Equal(("1.0.0", true), (Record.Version, Record.Incomplete));
    }

    [Fact]
    public async Task GoingBackPastAStuckFileOnlyTheNewerVersionHas_SaysSo_AndItIsStillTheMods()
    {
        _retention = RemovedModsRetention.UntilCleared;
        await Install("1.0.0", (A, "a1"));
        await Install("2.0.0", (A, "a2"), (Newer, "n2"));

        using (new Stuck(Full(Newer))) Assert.Equal([Newer], GoBack().NotSwapped);

        Assert.Equal(("1.0.0", true), (Record.Version, Record.Incomplete));
        Assert.Equal([A, Newer], Record.Files.Order());
        Assert.True(Record.FingerprintFor(Newer)!.Matches(Full(Newer)));

        await Install("1.0.0", (A, "a1"));

        Assert.False(File.Exists(Full(Newer)));
        AssertWhole("1.0.0");
    }

    [Theory]
    [InlineData(RemovedModsRetention.DeleteStraightAway)]
    [InlineData(RemovedModsRetention.OneDay)]
    public async Task GoingBackPastAStuckFileBothHave_ReadsAsPartlyInstalled_AndKeepsTheOldCopy(RemovedModsRetention retention)
    {
        _retention = RemovedModsRetention.UntilCleared;
        await Install("1.0.0", (A, "a1"), (B, "b1"));
        await Install("2.0.0", (A, "a2"), (B, "b2"));

        UndoResult back;
        using (new Stuck(Full(B))) back = GoBack();

        Assert.Equal([B], back.NotSwapped);
        Assert.Equal([B], back.Blocked);
        Assert.Equal(("a1", "b2"), (Read(A), Read(B)));
        Assert.Equal(("1.0.0", true), (Record.Version, Record.Incomplete));
        Assert.True(Record.FingerprintFor(B)!.Matches(Full(B)));

        _retention = retention;
        var later = DateTimeOffset.Now.AddDays(3);
        Service().PruneRemoved(_install, later);
        Assert.Contains(Held, h => File.Exists(Path.Combine(h.Folder, RemovedMods.FilesFolder, B)));

        await Install("1.0.0", (A, "a1"), (B, "b1"));
        AssertWhole("1.0.0");
        Service().PruneRemoved(_install, later);
        Assert.Empty(Held);
    }

    [Fact]
    public async Task GoingBackPastAPathTakenSince_ReadsAsPartlyInstalled()
    {
        _retention = RemovedModsRetention.UntilCleared;
        await Install("1.0.0", (A, "a1"), (B, "b1"));
        await Install("2.0.0", (A, "a2"));
        Write(B, "the user's own");

        var back = GoBack();

        Assert.Equal([B], back.Blocked);
        Assert.Empty(back.NotSwapped);
        Assert.Equal("the user's own", Read(B));
        Assert.True(Record.Incomplete);
    }

    [Fact]
    public async Task DeleteStraightAway_LetsTheOldVersionGoOnceTheUpdateIsIn()
    {
        await Install("1.0.0", (A, "a1"), (B, "b1"));
        var result = await Install("2.0.0", (A, "a2"), (B, "b2"));

        Assert.False(result.PreviousHeld);
        Assert.Empty(Held);
        Assert.Equal(("a2", "b2"), (Read(A), Read(B)));
    }

    [Fact]
    public async Task DeleteStraightAway_LetsAFailedUpdatesOldVersionGoOnceALaterOneIsIn()
    {
        await FailedUpdate();
        Assert.NotEmpty(Held);

        await Install("2.0.0", (A, "a2"), (B, "b2"));

        Assert.False(Record.Incomplete);
        Assert.Empty(Held);
    }

    [Fact]
    public async Task DeleteStraightAway_LetsTheNewerVersionGoOnceGoneBack()
    {
        _retention = RemovedModsRetention.UntilCleared;
        await Install("1.0.0", (A, "a1"));
        Assert.True((await Install("2.0.0", (A, "a2"))).PreviousHeld);
        _retention = RemovedModsRetention.DeleteStraightAway;

        Assert.True(Service().RevertUpdate(_install, Record, Assert.Single(Held).Folder).Ran);

        Assert.Equal("a1", Read(A));
        Assert.Empty(Held);
    }

    [Fact]
    public async Task TheOldVersionOutlivesItsTimeWhileTheModIsPartlyInstalled()
    {
        _retention = RemovedModsRetention.OneDay;
        await FailedUpdate();
        var later = DateTimeOffset.Now.AddDays(3);

        Assert.Equal(0, Service().PruneRemoved(_install, later));

        await Install("2.0.0", (A, "a2"), (B, "b2"));
        Assert.Equal(2, Service().PruneRemoved(_install, later));
        Assert.Empty(Held);
    }

    [Fact]
    public async Task ARemovalStillGoesStraightAway()
    {
        await Install("1.0.0", (A, "a1"));
        await Service().UninstallAsync(_install, Record);

        Assert.Empty(Held);
    }

    // ---- Files changed since install that the new version doesn't have ----

    private async Task<ModInstallResult> UpdateWithoutTheNotes()
    {
        _retention = RemovedModsRetention.UntilCleared;
        await Install("1.0.0", (A, "a1"), (Notes, "theirs"));
        Write(Notes, "mine");
        return await Install("2.0.0", (A, "a2"));
    }

    [Fact]
    public async Task AChangedFileTheUpdateDropped_StaysAndIsSaidAndIsStillTheMods()
    {
        var result = await UpdateWithoutTheNotes();

        Assert.Equal([Notes], result.ChangedLeft);
        Assert.Equal("mine", Read(Notes));
        Assert.Equal([A, Notes], Record.Files.Order());
        Assert.False(Record.Incomplete);
        Assert.False(Record.FingerprintFor(Notes)!.Matches(Full(Notes)));
    }

    [Fact]
    public async Task ItIsStillKnownAfterTheNextUpdate_AndARemovalLeavesItAndSaysSo()
    {
        await UpdateWithoutTheNotes();
        await Install("3.0.0", (A, "a3"));
        Assert.Contains(Notes, Record.Files);

        var removed = await Service().UninstallAsync(_install, Record, ConfigAction.Delete);

        Assert.Equal([Notes], removed.KeptChanged);
        Assert.Empty(removed.FoldersLeft);
        Assert.Equal("mine", Read(Notes));
    }

    [Fact]
    public async Task ALaterVersionThatHasItAgain_PlacesItsOwn_AndHoldsYours()
    {
        await UpdateWithoutTheNotes();
        await Install("3.0.0", (A, "a3"), (Notes, "theirs again"));

        Assert.Equal("theirs again", Read(Notes));
        Assert.Empty(Record.Overwrote);
        Assert.Equal("mine", File.ReadAllText(Path.Combine(Held[0].Folder, RemovedMods.FilesFolder, Notes)));
    }

    [Fact]
    public async Task GoingBackLeavesItInPlace()
    {
        await UpdateWithoutTheNotes();

        var back = Service().RevertUpdate(_install, Record, Assert.Single(Held).Folder);

        Assert.Empty(back.Blocked);
        Assert.Equal(("a1", "mine"), (Read(A), Read(Notes)));
        Assert.Equal([A, Notes], Record.Files.Order());
    }

    [Fact]
    public async Task GoingBack_KeepsAndSaysAFileOnlyTheNewerVersionHadThatYouChanged()
    {
        _retention = RemovedModsRetention.UntilCleared;
        await Install("1.0.0", (A, "a1"));
        await Install("2.0.0", (A, "a2"), (Notes, "theirs"));
        Write(Notes, "mine");

        var back = Service().RevertUpdate(_install, Record, Assert.Single(Held).Folder);

        Assert.Equal([Notes], back.ChangedLeft);
        Assert.Equal("mine", Read(Notes));
        Assert.Contains(Notes, Record.Files);
        Assert.False(Record.FingerprintFor(Notes)!.Matches(Full(Notes)));
    }

    [Fact]
    public async Task AChangedConfigTheUpdateDropped_IsNotReportedAsRemoved()
    {
        await Install("1.0.0", (ServerDll, "s1"), (Config, """{ "a": 1 }"""));
        Write(Config, """{ "a": 2 }""");

        var result = await Install("2.0.0", (ServerDll, "s2"));

        Assert.Equal([Config], result.ChangedLeft);
        Assert.Equal(ConfigOutcomeKind.KeptChanged, Assert.Single(result.Configs!.Files).Kind);
        Assert.Equal("""{ "a": 2 }""", Read(Config));
        Assert.Null(_carry.Baselines.Find(_mod.Id, false, "2.0.0", Config));
    }

    [Fact]
    public async Task AnUnchangedFileTheUpdateDropped_GoesWithTheOldVersion()
    {
        _retention = RemovedModsRetention.UntilCleared;
        await Install("1.0.0", (A, "a1"), (Notes, "theirs"));

        var result = await Install("2.0.0", (A, "a2"));

        Assert.Empty(result.ChangedLeft);
        Assert.False(File.Exists(Full(Notes)));
        Assert.Equal([A], Record.Files);
    }

    [Fact]
    public async Task WhenTheUpdateFails_AChangedFileIsStillTheMods()
    {
        await Install("1.0.0", (A, "a1"), (B, "b1"), (Notes, "theirs"));
        Write(Notes, "mine");
        using (new Stuck(Full(B)))
            await Assert.ThrowsAsync<ModInstallException>(() => Install("2.0.0", (A, "a2"), (B, "b2")));

        Assert.Equal([A, B, Notes], Record.Files.Order());
        Assert.False(Record.FingerprintFor(Notes)!.Matches(Full(Notes)));
        Assert.Equal("mine", Read(Notes));
    }
}
