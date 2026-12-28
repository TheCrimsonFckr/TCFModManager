using System.Net;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

//
// Going back to the version an update replaced, stopped in the middle: the next start carries on from
// wherever it had got to, so the mod ends up whole and never drops off the record.
//
public class InterruptedGoBackTests : IDisposable
{
    private const string A = "BepInEx/plugins/Mod/a.dll";
    private const string B = "BepInEx/plugins/Mod/held/b.dll";
    private const string Newer = "BepInEx/plugins/Mod/n.dll";
    private const string Config = "SPT/user/mods/Mod/config/config.json";

    private static readonly string[] OldFiles = [A, B, Config];
    private static readonly string[] NewFiles = [A, B, Newer, Config];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "tcfmm-goback-" + Guid.NewGuid().ToString("N"));
    private readonly string _install;
    private readonly ModInstallManifestService _manifest;
    private readonly ConfigCarryOver _carry;
    private readonly InstallTarget _mod = new(Random.Shared.Next(700_000, 799_999), false, "Mod", null, null, null);
    private RemovedModsRetention _retention = RemovedModsRetention.UntilCleared;

    public InterruptedGoBackTests()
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

        var kept = Path.Combine(AppPaths.DataDirectory, ModInstallService.OverwrittenDirectoryName, _mod.Id.ToString());
        try { if (Directory.Exists(kept)) Directory.Delete(kept, recursive: true); } catch (IOException) { }
    }

    private string Full(string relative) => Path.Combine(_install, relative.Replace('/', Path.DirectorySeparatorChar));

    private string Read(string relative) => File.Exists(Full(relative)) ? File.ReadAllText(Full(relative)) : "(missing)";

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

    private Task Install(string version, params (string, string)[] files) =>
        Service(ArchiveFileTests.Zip(files))
            .InstallAsync(_mod, new ModVersion { Id = 1, Version = version, Link = "https://example.test/a" }, _install);

    private Task InstallOld() => Install("1.0.0", (A, "a1"), (B, "b1"), (Config, """{ "a": 1 }"""));

    private Task InstallNew() => Install("2.0.0", (A, "a2"), (B, "b2"), (Newer, "n2"), (Config, """{ "a": 1, "b": 2 }"""));

    private InstalledModRecord Record => _manifest.Load().Find(_mod.Id, false)!;

    private (string Folder, RemovalLog Log) Offered => RemovedMods.LatestReplaced(_install, _mod.Id, false, Record.Version)!.Value;

    private IReadOnlyList<string> NextStart() => Service().RecoverInterruptedInstalls(_install);

    private UndoResult GoBack() => Service().RevertUpdate(_install, Record, Offered.Folder);

    private (string, string, string) Dlls => (Read(A), Read(B), Read(Newer));

    // The newer version part way out, as the app leaves it when it is stopped there.
    private void StopWhileTheNewerVersionMovesOut(int moved, bool finished = false)
    {
        var (folder, log) = Offered;
        var newer = Record;
        Service().StartGoingBack(folder, log, newer);

        var session = RemovedMods.Begin(_install, newer.Name, RemovalKind.ReplacedByUpdate, newer);
        foreach (var file in NewFiles.Take(moved))
        {
            session.MoveFileIn(Full(file), file);
            session.Note(file, RemovalOutcome.Moved);
        }

        if (finished) new RemovedMods(() => _retention).Finish(session);
    }

    // The older version on record, with this many of its files back.
    private void StopWhileTheOlderFilesComeBack(int back)
    {
        var folder = Offered.Folder;
        StopWhileTheNewerVersionMovesOut(NewFiles.Length, finished: true);

        var older = RemovedMods.ReadLog(folder)!.Record!;
        older.Incomplete = true;
        _manifest.Change(m =>
        {
            m.Mods.RemoveAll(r => r.ModId == older.ModId);
            m.Mods.Add(older);
        });

        foreach (var file in OldFiles.Take(back))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Full(file))!);
            File.Move(Path.Combine(folder, RemovedMods.FilesFolder, file), Full(file));
        }
    }

    private void AssertWhole(string version)
    {
        Assert.Equal((version, false), (Record.Version, Record.Incomplete));
        Assert.All(Record.Files, f => Assert.True(File.Exists(Full(f)), f));
        Assert.DoesNotContain(RemovedMods.List(_install), h => h.Log.InProgress);
    }

    private void AssertBackAndForwardAgain()
    {
        AssertWhole("1.0.0");
        Assert.Equal(("a1", "b1", "(missing)"), Dlls);
        Assert.Equal(OldFiles.Order(), Record.Files.Order());

        var forward = GoBack();

        Assert.Empty(forward.Blocked.Concat(forward.NotSwapped));
        AssertWhole("2.0.0");
        Assert.Equal(("a2", "b2", "n2"), Dlls);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task StoppedWhileTheNewerVersionMovesOut_TheNextStartFinishesIt(int moved)
    {
        await InstallOld();
        await InstallNew();
        StopWhileTheNewerVersionMovesOut(moved);

        Assert.Equal(("2.0.0", true), (Record.Version, Record.Incomplete));
        Assert.Empty(NextStart());

        AssertBackAndForwardAgain();
    }

    [Fact]
    public async Task StoppedOnceTheNewerVersionIsOut_TheNextStartFinishesIt()
    {
        await InstallOld();
        await InstallNew();
        StopWhileTheNewerVersionMovesOut(NewFiles.Length, finished: true);

        Assert.Empty(NextStart());

        AssertBackAndForwardAgain();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task StoppedWhileTheOlderFilesComeBack_TheNextStartFinishesIt(int back)
    {
        await InstallOld();
        await InstallNew();
        StopWhileTheOlderFilesComeBack(back);

        Assert.Empty(NextStart());

        AssertBackAndForwardAgain();
    }

    [Fact]
    public async Task ASettingChangedSinceIsKept_WhereverItStopped()
    {
        await InstallOld();
        await InstallNew();
        Write(Config, """{ "a": 7, "b": 2 }""");
        StopWhileTheNewerVersionMovesOut(3);

        Assert.Empty(NextStart());

        Assert.Equal("""{ "a": 7, "b": 2 }""", Read(Config));
        AssertBackAndForwardAgain();
        Assert.Equal("""{ "a": 7, "b": 2 }""", Read(Config));
    }

    [Fact]
    public async Task ASettingChangedSinceIsKept_WhenItStoppedWithTheOlderVersionOnRecord()
    {
        await InstallOld();
        await InstallNew();
        StopWhileTheOlderFilesComeBack(2);
        Write(Config, """{ "a": 7, "b": 2 }""");

        Assert.Empty(NextStart());

        Assert.Equal("""{ "a": 7, "b": 2 }""", Read(Config));
        AssertBackAndForwardAgain();
    }

    [Fact]
    public async Task ASettingOfTheNewerVersionThatWasStuck_LeavesItPartlyInstalled()
    {
        await InstallOld();
        await InstallNew();
        var print = Record.FingerprintFor(Config)!;
        StopWhileTheOlderFilesComeBack(2);
        Write(Config, """{ "a": 1, "b": 2 }""");
        _manifest.Change(m =>
        {
            var now = m.Find(_mod.Id, false)!;
            now.Fingerprints.RemoveAll(p => p.Path == Config);
            now.Fingerprints.Add(print);
        });

        Assert.Equal(["Mod"], NextStart());

        Assert.Equal(("1.0.0", true), (Record.Version, Record.Incomplete));
        Assert.Equal(("a1", "b1", "(missing)"), Dlls);
        Assert.Contains(RemovedMods.List(_install), h => h.Log is { Undone: true, InProgress: false } && File.Exists(Path.Combine(h.Folder, RemovedMods.FilesFolder, Config)));
        Assert.Empty(NextStart());
    }

    [Theory]
    [InlineData("BepInEx/plugins/shared.dll")]
    [InlineData("BepInEx/plugins/shared.txt")]
    public async Task AFileOfTheUsersThatAlreadyWentBackStaysTheirs(string theirs)
    {
        Write(theirs, "mine");
        await InstallOld();
        await Install("2.0.0", (A, "a2"), (B, "b2"), (theirs, "n2"));
        Assert.Single(Record.Overwrote);
        var (folder, log) = Offered;
        var newer = Record;
        Service().StartGoingBack(folder, log, newer);
        var session = RemovedMods.Begin(_install, newer.Name, RemovalKind.ReplacedByUpdate, newer);
        session.MoveFileIn(Full(theirs), theirs);
        Write(theirs, "mine");

        Assert.Empty(NextStart());

        AssertWhole("1.0.0");
        Assert.Equal("mine", Read(theirs));
        Assert.Empty(Record.Overwrote);
        Assert.Equal(OldFiles.Order(), Record.Files.Order());
        Assert.DoesNotContain(RemovedMods.List(_install), h => File.Exists(Path.Combine(h.Folder, RemovedMods.FilesFolder, theirs))
            && File.ReadAllText(Path.Combine(h.Folder, RemovedMods.FilesFolder, theirs)) == "mine");
    }

    [Fact]
    public async Task AnotherGoBackPressedBeforeItWasFinished_StartsFromTheVersionItFinishedAt()
    {
        await InstallOld();
        await InstallNew();
        await Install("3.0.0", (A, "a3"), (B, "b3"));
        var one = RemovedMods.List(_install).Single(h => h.Log.Record!.Version == "1.0.0").Folder;
        var three = Record;
        Service().StartGoingBack(Offered.Folder, Offered.Log, three);

        Service().RevertUpdate(_install, three, one);

        AssertWhole("1.0.0");
        Assert.Equal(("a1", "b1", "(missing)"), Dlls);
        Assert.Equal("2.0.0", Offered.Log.Record!.Version);
        GoBack();
        AssertWhole("2.0.0");
        Assert.Equal(("a2", "b2", "n2"), Dlls);
    }

    [Fact]
    public async Task AVersionThatWasAlreadyPartlyInstalledStillReadsSo()
    {
        await InstallOld();
        await InstallNew();
        _manifest.Change(m => m.Find(_mod.Id, false)!.Incomplete = true);
        await Install("3.0.0", (A, "a3"));
        var two = RemovedMods.List(_install).Single(h => h.Log.Record!.Version == "2.0.0");
        Service().StartGoingBack(two.Folder, two.Log, Record);

        Assert.Equal(["Mod"], NextStart());

        Assert.Equal(("2.0.0", true), (Record.Version, Record.Incomplete));
        Assert.Equal(("a2", "b2", "n2"), Dlls);
    }

    [Fact]
    public async Task TheVersionBeingLeftIsHeldAsWhole_ThoughItsRecordSaidPartly()
    {
        await InstallOld();
        await InstallNew();
        StopWhileTheNewerVersionMovesOut(0);

        NextStart();

        Assert.False(Offered.Log.Record!.Incomplete);
    }

    [Fact]
    public async Task InstalledAgainSince_ItIsLeftAsItIs()
    {
        await InstallOld();
        await InstallNew();
        StopWhileTheNewerVersionMovesOut(0);
        _manifest.Change(m =>
        {
            var now = m.Find(_mod.Id, false)!;
            var again = new InstalledModRecord
            {
                ModId = now.ModId, Name = now.Name, Version = now.Version, InstalledAt = now.InstalledAt.AddMinutes(5), Files = now.Files,
                Fingerprints = now.Fingerprints, InstallPath = now.InstallPath,
            };
            m.Mods.Remove(now);
            m.Mods.Add(again);
        });

        Assert.Empty(NextStart());

        Assert.Equal(("2.0.0", false), (Record.Version, Record.Incomplete));
        Assert.Equal(("a2", "b2", "n2"), Dlls);
        Assert.Equal("1.0.0", Offered.Log.Record!.Version);
        Assert.False(Offered.Log.InProgress);
    }

    [Fact]
    public async Task ClearRemovedModsLeavesTheVersionBeingGoneBackTo()
    {
        await InstallOld();
        await InstallNew();
        StopWhileTheNewerVersionMovesOut(NewFiles.Length, finished: true);

        Assert.Equal(1, RemovedMods.Clear(_install).Left);

        Assert.Empty(NextStart());
        AssertWhole("1.0.0");
    }

    [Fact]
    public async Task RemovingTheModBeforeItWasFinished_RemovesWhatIsThere()
    {
        await InstallOld();
        await InstallNew();
        StopWhileTheNewerVersionMovesOut(2);

        await Service().UninstallAsync(_install, Record, ConfigAction.Preserve);

        Assert.Null(_manifest.Load().Find(_mod.Id, false));
        Assert.Equal(("(missing)", "(missing)", "(missing)"), Dlls);
    }

    [Fact]
    public async Task UnderDeleteStraightAway_NeitherVersionIsLetGoUntilItIsFinished()
    {
        await InstallOld();
        await InstallNew();
        StopWhileTheNewerVersionMovesOut(2);
        _retention = RemovedModsRetention.DeleteStraightAway;

        Service().PruneRemoved(_install, DateTimeOffset.Now.AddDays(3));
        Assert.Empty(NextStart());

        AssertWhole("1.0.0");
        Assert.Equal(("a1", "b1", "(missing)"), Dlls);
        Assert.Empty(RemovedMods.List(_install));
    }

    [Fact]
    public async Task GoingBackWithOneHalfOfTheOldVersionGone_SaysWhatIsMissing()
    {
        await InstallOld();
        var old = Record;
        RemovedMods.Begin(_install, old.Name, RemovalKind.ReplacedByUpdate, old).MoveFileIn(Full(A), A);
        NextStart();
        _manifest.Change(m => m.Find(_mod.Id, false)!.Incomplete = true);
        await InstallNew();
        foreach (var half in RemovedMods.List(_install).Where(h => h.Log.Record!.Incomplete)) Directory.Delete(half.Folder, recursive: true);

        var back = GoBack();

        Assert.Equal([B, Config], back.NotSwapped.Order());
        Assert.Equal(("1.0.0", true), (Record.Version, Record.Incomplete));
    }

    // An update stopped while the old version was moving out leaves that version in two holding folders.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task GoingBackAfterAnUpdateThatWasStoppedAndRepaired_BringsBothHalvesBack(int moved)
    {
        await InstallOld();
        Write(Config, """{ "a": 7 }""");
        var old = Record;
        var session = RemovedMods.Begin(_install, old.Name, RemovalKind.ReplacedByUpdate, old);
        foreach (var file in OldFiles.Take(moved)) session.MoveFileIn(Full(file), file);
        NextStart();
        _manifest.Change(m => m.Find(_mod.Id, false)!.Incomplete = true);
        await InstallNew();

        var back = GoBack();

        Assert.Empty(back.Blocked.Concat(back.NotSwapped));
        AssertWhole("1.0.0");
        Assert.Equal(("a1", "b1", "(missing)"), Dlls);
        Assert.Contains("7", Read(Config));
    }
}
