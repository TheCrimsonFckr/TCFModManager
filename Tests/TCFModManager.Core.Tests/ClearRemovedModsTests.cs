using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

// OPEN-103 S19: Clear removed mods says what it couldn't delete, and stays out of a change under way.
[Collection(InstallGateCollection.Name)]
public class ClearRemovedModsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "tcfmm-clear-" + Guid.NewGuid().ToString("N"));
    private readonly string _install;

    public ClearRemovedModsTests()
    {
        _install = Path.Combine(_root, "install");
        Directory.CreateDirectory(_install);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private RemovalSession Held(string name, int bytes, bool finished = true)
    {
        var session = RemovedMods.Begin(_install, name, RemovalKind.HandInstalled, null);
        var files = Path.Combine(session.Folder, RemovedMods.FilesFolder);
        Directory.CreateDirectory(files);
        File.WriteAllBytes(Path.Combine(files, "mod.dll"), new byte[bytes]);
        if (finished) new RemovedMods(() => RemovedModsRetention.UntilCleared).Finish(session);
        return session;
    }

    // A file in use on Windows; on Linux, where that stops nothing, a folder that can't be changed.
    private sealed class Locked : IDisposable
    {
        private readonly FileStream? _open;
        private readonly string _folder;

        public Locked(string file)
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

    [Fact]
    public void EverythingGone_SaysHowMuchWasFreed()
    {
        Held("One", 1000);
        Held("Two", 2000);
        var size = RemovedMods.Size(_install);

        Assert.Equal(new ClearedRemovals(2, 0, size, 0), RemovedMods.Clear(_install));
        Assert.Equal(0, RemovedMods.Size(_install));
    }

    [Fact]
    public void AFileInUse_IsCountedAsLeft_AndTheRestStillGoes()
    {
        var stuck = Held("Stuck", 5000);
        Held("Goes", 1000);
        var file = Path.Combine(stuck.Folder, RemovedMods.FilesFolder, "mod.dll");
        var size = RemovedMods.Size(_install);

        using (new Locked(file))
        {
            var cleared = RemovedMods.Clear(_install);

            Assert.Equal((1, 1), (cleared.Deleted, cleared.Left));
            Assert.Equal(RemovedMods.Size(_install), cleared.LeftBytes);
            Assert.InRange(cleared.LeftBytes, 5000, size - 1000);
            Assert.Equal(size - cleared.LeftBytes, cleared.FreedBytes);
        }

        Assert.True(File.Exists(file));
        var again = RemovedMods.Clear(_install);
        Assert.Equal((1, 0), (again.Deleted, again.Left));
    }

    [Fact]
    public void AHalfClearedRemoval_IsNotOfferedForUndo()
    {
        var stuck = Held("Stuck", 5000);
        Assert.Single(RemovedMods.Undoable(_install));

        using (new Locked(Path.Combine(stuck.Folder, RemovedMods.FilesFolder, "mod.dll")))
        {
            RemovedMods.Clear(_install);
            Assert.Empty(RemovedMods.Undoable(_install));
        }
    }

    [Fact]
    public void ARemovalThatWasCutOff_IsLeft()
    {
        var cutOff = Held("CutOff", 5000, finished: false);

        var cleared = RemovedMods.Clear(_install);

        Assert.Equal((0, 1), (cleared.Deleted, cleared.Left));
        Assert.True(File.Exists(Path.Combine(cutOff.Folder, RemovedMods.FilesFolder, "mod.dll")));
    }

    [Fact]
    public async Task WaitsForAChangeUnderWay()
    {
        var held = Held("Held", 1000);
        var release = new TaskCompletionSource();
        var change = InstallGate.RunAsync(InstallWork.Install, "Mod", () => release.Task);

        var clear = Task.Run(() => RemovedMods.Clear(_install));
        await Task.Delay(200);
        Assert.False(clear.IsCompleted);
        Assert.True(Directory.Exists(held.Folder));

        release.SetResult();
        await change;
        Assert.Equal(1, (await clear).Deleted);
    }

    [Fact]
    public void WithNothingHeld_DoesNothing() => Assert.Equal(new ClearedRemovals(0, 0, 0, 0), RemovedMods.Clear(_install));
}
