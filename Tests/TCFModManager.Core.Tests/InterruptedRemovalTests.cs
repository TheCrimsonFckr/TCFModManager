using System.Net;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

//
// OPEN-103 S14: a removal the app was stopped in the middle of. Its removal.json is there from the
// start, so the next start knows what had moved and Undo can put it back.
//
public class InterruptedRemovalTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "tcfmm-cutoff-" + Guid.NewGuid().ToString("N"));
    private readonly string _install;
    private readonly ModInstallManifestService _manifest;
    private readonly UninstalledModStore _uninstalled;
    private RemovedModsRetention _retention = RemovedModsRetention.UntilCleared;

    private static int _nextId = 980_000 + Random.Shared.Next(0, 10_000) * 10;
    private readonly List<int> _ids = [];

    public InterruptedRemovalTests()
    {
        _install = Path.Combine(_root, "install");
        Write("EscapeFromTarkov.exe", "game");
        Write("SPT/SPT.Server.exe", "server");
        _manifest = new ModInstallManifestService(Path.Combine(_root, "installedMods.json"));
        _uninstalled = new UninstalledModStore(Path.Combine(_root, "uninstalledMods.json"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }

        foreach (var id in _ids)
        {
            var kept = Path.Combine(AppPaths.DataDirectory, ModInstallService.OverwrittenDirectoryName, id.ToString());
            try { if (Directory.Exists(kept)) Directory.Delete(kept, recursive: true); }
            catch (IOException) { }
        }
    }

    private string Full(string relative) => Path.Combine(_install, relative.Replace('/', Path.DirectorySeparatorChar));

    private void Write(string relative, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full(relative))!);
        File.WriteAllText(Full(relative), content);
    }

    private string Read(string relative) => File.ReadAllText(Full(relative));

    private sealed class ArchiveHandler(byte[] body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
    }

    private ModInstallService Service(byte[]? archive = null) => new(
        new ModDownloadService(new HttpClient(new ArchiveHandler(archive ?? []))),
        _manifest,
        removedMods: new RemovedMods(() => _retention),
        uninstalledMods: _uninstalled);

    private async Task<InstalledModRecord> Install(params (string Path, string Content)[] files)
    {
        var id = Interlocked.Add(ref _nextId, 1);
        _ids.Add(id);
        await Service(ArchiveFileTests.Zip(files)).InstallAsync(
            new InstallTarget(id, false, $"Cut off {id}", null, null, null),
            new ModVersion { Id = 1, Version = "1.0.0", Link = "https://example.test/a" }, _install);
        return Now(id)!;
    }

    private InstalledModRecord? Now(int id) => _manifest.Load().Find(id, false);

    private RemovalSession Begin(InstalledModRecord record, RemovalKind kind = RemovalKind.AppInstalled) =>
        RemovedMods.Begin(_install, record.Name, kind, record);

    private void Move(RemovalSession session, string relative) => session.MoveFileIn(Full(relative), relative);

    private const string A = "BepInEx/plugins/Mod/a.dll";
    private const string B = "BepInEx/plugins/Mod/b.dll";

    [Fact]
    public async Task HalfWay_TheModReadsPartlyInstalled_AndUndoPutsItBack()
    {
        var record = await Install((A, "a"), (B, "b"));
        Move(Begin(record), A);

        Assert.Equal([record.Name], Service().RecoverInterruptedInstalls(_install));

        Assert.True(Now(record.ModId)!.Incomplete);
        Assert.Equal([B], Now(record.ModId)!.Files);
        Assert.False(_uninstalled.Contains(record.ModId, false));

        var (folder, log) = Assert.Single(RemovedMods.Undoable(_install));
        Assert.Equal([new RemovalEntry(A, RemovalOutcome.Moved)], log.Entries);

        var undo = Service().UndoRemoval(_install, folder);

        Assert.True(undo.Ran);
        Assert.Empty(undo.Blocked);
        Assert.Equal(("a", "b"), (Read(A), Read(B)));
        Assert.False(Now(record.ModId)!.Incomplete);
        Assert.Equal(2, Now(record.ModId)!.Files.Count);
    }

    [Fact]
    public async Task HalfWay_ADisabledModComesBackDisabled()
    {
        var record = await Install((A, "a"), (B, "b"));
        const string offA = "BepInEx/plugins.disabled/Mod/a.dll";
        const string offB = "BepInEx/plugins.disabled/Mod/b.dll";
        Directory.CreateDirectory(Full("BepInEx/plugins.disabled"));
        Directory.Move(Full("BepInEx/plugins/Mod"), Full("BepInEx/plugins.disabled/Mod"));
        Move(Begin(record), offA);

        Service().RecoverInterruptedInstalls(_install);
        Assert.Equal([B], Now(record.ModId)!.Files);

        Service().UndoRemoval(_install, Assert.Single(RemovedMods.Undoable(_install)).Folder);
        Assert.Equal(("a", "b"), (Read(offA), Read(offB)));
    }

    [Fact]
    public async Task HalfWay_RemovingTheRestFinishesIt_AndBothUndoInEitherOrder()
    {
        foreach (var newestFirst in new[] { true, false })
        {
            var record = await Install((A, "a"), (B, "b"));
            Move(Begin(record), A);
            Service().RecoverInterruptedInstalls(_install);

            await Service().UninstallAsync(_install, Now(record.ModId)!, ConfigAction.Delete);

            Assert.Null(Now(record.ModId));
            Assert.False(Directory.Exists(Full("BepInEx/plugins/Mod")));

            var held = RemovedMods.Undoable(_install);
            Assert.Equal(2, held.Count);
            if (!newestFirst) held.Reverse();
            foreach (var (folder, _) in held) Assert.True(Service().UndoRemoval(_install, folder).Ran);

            Assert.Equal(("a", "b"), (Read(A), Read(B)));
            Assert.False(Now(record.ModId)!.Incomplete);
            Assert.Equal(2, Now(record.ModId)!.Files.Count);
            await Service().UninstallAsync(_install, Now(record.ModId)!, ConfigAction.Delete);
            RemovedMods.Clear(_install);
        }
    }

    [Fact]
    public async Task WithEveryFileMoved_TheRemovalIsFinished()
    {
        Write("BepInEx/plugins/Shared/s.dll", "someone else's");
        var record = await Install((A, "a"), ("BepInEx/plugins/Shared/s.dll", "the mod's"));
        var session = Begin(record);
        Move(session, A);
        Move(session, "BepInEx/plugins/Shared/s.dll");

        Assert.Empty(Service().RecoverInterruptedInstalls(_install));

        Assert.Null(Now(record.ModId));
        Assert.True(_uninstalled.Contains(record.ModId, false));
        Assert.False(Directory.Exists(Full("BepInEx/plugins/Mod")));
        Assert.Equal("someone else's", Read("BepInEx/plugins/Shared/s.dll"));

        Assert.True(Service().UndoRemoval(_install, Assert.Single(RemovedMods.Undoable(_install)).Folder).Ran);
        Assert.Equal(("a", "the mod's"), (Read(A), Read("BepInEx/plugins/Shared/s.dll")));
        Assert.False(_uninstalled.Contains(record.ModId, false));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CutOffWhilePuttingBackWhatTheModReplaced_ItIsFinishedAndUndoStillWorks(bool copyMovedToo)
    {
        const string shared = "BepInEx/plugins/Shared/s.dll";
        const string other = "BepInEx/plugins/Shared/t.dll";
        Write(shared, "someone else's");
        Write(other, "someone else's too");
        var record = await Install((shared, "the mod's"), (other, "the mod's too"));
        var session = Begin(record);
        Move(session, shared);
        Move(session, other);
        var original = record.Overwrote.Single(o => o.Path == shared);
        File.Copy(Path.Combine(AppPaths.DataDirectory, original.BackupPath), Full(shared));
        if (copyMovedToo) session.MoveOriginalIn(original.BackupPath);

        Service().RecoverInterruptedInstalls(_install);

        Assert.Null(Now(record.ModId));
        Assert.Equal(("someone else's", "someone else's too"), (Read(shared), Read(other)));

        var (folder, log) = Assert.Single(RemovedMods.Undoable(_install));
        Assert.Equal(2, log.Entries.Count(e => e.Outcome == RemovalOutcome.OriginalRestored));
        Assert.Empty(Service().UndoRemoval(_install, folder).Blocked);
        Assert.Equal(("the mod's", "the mod's too"), (Read(shared), Read(other)));
        Assert.All(record.Overwrote, o => Assert.True(File.Exists(Path.Combine(AppPaths.DataDirectory, o.BackupPath))));
    }

    [Fact]
    public async Task HalfWay_WhatTheModReplacedIsStillOwedByTheRestOfIt()
    {
        const string shared = "BepInEx/plugins/Shared/s.dll";
        Write(shared, "someone else's");
        var record = await Install((A, "a"), (shared, "the mod's"));
        Move(Begin(record), shared);

        Service().RecoverInterruptedInstalls(_install);
        await Service().UninstallAsync(_install, Now(record.ModId)!, ConfigAction.Delete);

        Assert.Equal("someone else's", Read(shared));
    }

    [Fact]
    public async Task CutOffAfterTheRecordWent_ItIsStillUndoable()
    {
        var record = await Install((A, "a"));
        Move(Begin(record), A);
        _manifest.Change(m => m.Mods.Clear());

        Assert.Empty(Service().RecoverInterruptedInstalls(_install));

        Assert.True(_uninstalled.Contains(record.ModId, false));
        Assert.True(Service().UndoRemoval(_install, Assert.Single(RemovedMods.Undoable(_install)).Folder).Ran);
        Assert.Equal("a", Read(A));
        Assert.NotNull(Now(record.ModId));
    }

    [Fact]
    public async Task CutOffBeforeAnythingMoved_NothingChanges()
    {
        var record = await Install((A, "a"));
        Begin(record);

        Assert.Empty(Service().RecoverInterruptedInstalls(_install));

        Assert.False(Now(record.ModId)!.Incomplete);
        Assert.Empty(RemovedMods.List(_install));
        Assert.Empty(Directory.EnumerateDirectories(RemovedMods.Root(_install)));
    }

    // Stopped by its token right after the configs were kept, which is as far as it gets before the first file.
    [Fact]
    public async Task CutOffAfterTheConfigsWereKept_UndoBringsThemBack()
    {
        const string config = "user/mods/CfgMod/config/config.json";
        var record = await Install(("user/mods/CfgMod/mod.dll", "server"), (config, "{ \"a\": 1 }"));

        using var stop = new CancellationTokenSource();
        var held = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var other = InstallGate.RunAsync(InstallWork.Install, "Other", async () =>
        {
            held.SetResult();
            await release.Task;
        });
        await held.Task;
        var removal = Service().UninstallAsync(_install, record, ConfigAction.Keep, stop.Token);
        stop.Cancel();
        release.SetResult();
        await other;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => removal);
        Assert.False(File.Exists(Full("SPT/" + config)));

        Service().RecoverInterruptedInstalls(_install);
        Assert.True(Now(record.ModId)!.Incomplete);

        Assert.Empty(Service().UndoRemoval(_install, Assert.Single(RemovedMods.Undoable(_install)).Folder).Blocked);
        Assert.Equal("{ \"a\": 1 }", Read("SPT/" + config));
        Assert.False(Now(record.ModId)!.Incomplete);
    }

    [Fact]
    public void AModInstalledByHand_ComesBackWhole()
    {
        Write("BepInEx/plugins/One/one.dll", "one");
        Directory.CreateDirectory(Full("BepInEx/plugins/One/empty"));
        Write("SPT/user/mods/Two/two.dll", "two");
        string[] paths = ["BepInEx/plugins/One", "SPT/user/mods/Two"];
        var session = RemovedMods.Begin(_install, "By hand", RemovalKind.HandInstalled, record: null, planned: paths);
        session.MoveFolderIn(Full(paths[0]), paths[0]);

        Service().RecoverInterruptedInstalls(_install);

        var (folder, log) = Assert.Single(RemovedMods.Undoable(_install));
        Assert.Equal([new RemovalEntry(paths[0], RemovalOutcome.Moved)], log.Entries);
        Assert.Empty(Service().UndoRemoval(_install, folder).Blocked);
        Assert.Equal(("one", "two"), (Read("BepInEx/plugins/One/one.dll"), Read("SPT/user/mods/Two/two.dll")));
        Assert.True(Directory.Exists(Full("BepInEx/plugins/One/empty")));
    }

    [Fact]
    public async Task AnUpdateCutOffInItsRemoval_IsHeldAndClearedLikeAnyOther()
    {
        var record = await Install((A, "a"), (B, "b"));
        Move(Begin(record, RemovalKind.ReplacedByUpdate), A);

        Service().RecoverInterruptedInstalls(_install);

        Assert.Empty(RemovedMods.Undoable(_install));
        var (_, log) = Assert.Single(RemovedMods.List(_install));
        Assert.Equal([new RemovalEntry(A, RemovalOutcome.Moved)], log.Entries);
        Assert.Equal(1, new RemovedMods(() => RemovedModsRetention.OneDay).Prune(_install, DateTimeOffset.Now.AddDays(2)));
    }

    [Fact]
    public async Task ARemovalStillRunningIsNotOfferedForUndo_NorCleared()
    {
        var record = await Install((A, "a"), (B, "b"));
        Move(Begin(record), A);

        Assert.Empty(RemovedMods.Undoable(_install));
        Assert.Equal(0, new RemovedMods(() => RemovedModsRetention.DeleteStraightAway).Prune(_install, DateTimeOffset.Now));
    }

    [Fact]
    public async Task SettlingItTwiceChangesNothing()
    {
        var record = await Install((A, "a"), (B, "b"));
        Move(Begin(record), A);
        Service().RecoverInterruptedInstalls(_install);
        var before = File.ReadAllText(_manifest.FilePath);

        Assert.Empty(Service().RecoverInterruptedInstalls(_install));

        Assert.Equal(before, File.ReadAllText(_manifest.FilePath));
        Assert.Single(RemovedMods.Undoable(_install));
    }
}
