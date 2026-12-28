using System.Net;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

[Collection(InstallGateCollection.Name)]
public class PartlyFailedRemovalTests : IDisposable
{
    private const string A = "BepInEx/plugins/Mod/a.dll";
    private const string Shared = "BepInEx/plugins/Shared/s.dll";
    private const string Other = "BepInEx/plugins/Other/o.dll";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "tcfmm-stuckremoval-" + Guid.NewGuid().ToString("N"));
    private readonly string _install;
    private readonly ModInstallManifestService _manifest;
    private readonly InstallTarget _mod = new(Random.Shared.Next(990_000, 999_999), false, "Mod", null, null, null);
    private RemovedModsRetention _retention = RemovedModsRetention.FourteenDays;

    public PartlyFailedRemovalTests()
    {
        _install = Path.Combine(_root, "install");
        Write("EscapeFromTarkov.exe", "game");
        Write("SPT/SPT.Server.exe", "server");
        _manifest = new ModInstallManifestService(Path.Combine(_root, "installedMods.json"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }

        var kept = Path.Combine(AppPaths.DataDirectory, ModInstallService.OverwrittenDirectoryName, _mod.Id.ToString());
        try { if (Directory.Exists(kept)) Directory.Delete(kept, recursive: true); }
        catch (IOException) { }
    }

    private string Full(string relative) => Path.Combine(_install, relative.Replace('/', Path.DirectorySeparatorChar));

    private void Write(string relative, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full(relative))!);
        File.WriteAllText(Full(relative), content);
    }

    private string Read(string relative) => File.Exists(Full(relative)) ? File.ReadAllText(Full(relative)) : "(missing)";

    private sealed class ArchiveHandler(byte[] body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
    }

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

    private ModInstallService Service(byte[]? archive = null) => new(
        new ModDownloadService(new HttpClient(new ArchiveHandler(archive ?? []))),
        _manifest,
        removedMods: new RemovedMods(() => _retention));

    private async Task Install()
    {
        Write(Shared, "mine");
        Write(Other, "mine too");
        await Service(ArchiveFileTests.Zip([(A, "a"), (Shared, "the mod's"), (Other, "the mod's too")])).InstallAsync(
            _mod, new ModVersion { Id = 1, Version = "1.0.0", Link = "https://example.test/a" }, _install);
    }

    private InstalledModRecord? Now => _manifest.Load().Find(_mod.Id, false);

    private Task<UninstallResult> Remove() => Service().UninstallAsync(_install, Now!, ConfigAction.Delete);

    [Theory]
    [InlineData(RemovedModsRetention.DeleteStraightAway)]
    [InlineData(RemovedModsRetention.FourteenDays)]
    public async Task AFileTheModReplaced_ComesBackOnceTheStuckOneOverItGoes(RemovedModsRetention retention)
    {
        _retention = retention;
        await Install();

        using (new Stuck(Full(Shared))) await Remove();

        Assert.Equal(("the mod's", "mine too"), (Read(Shared), Read(Other)));
        Assert.True(Now!.Incomplete);
        Assert.Equal(Shared, Assert.Single(Now.Overwrote).Path);

        await Remove();

        Assert.Null(Now);
        Assert.Equal(("mine", "mine too"), (Read(Shared), Read(Other)));
    }

    [Fact]
    public async Task UndoingTheFirstRemoval_StillLeavesTheOriginalToComeBackLater()
    {
        await Install();
        using (new Stuck(Full(Shared))) await Remove();

        var (folder, _) = Assert.Single(RemovedMods.Undoable(_install));
        Assert.Empty(Service().UndoRemoval(_install, folder).Blocked);
        Assert.Equal(("the mod's", "the mod's too"), (Read(Shared), Read(Other)));

        await Remove();

        Assert.Equal(("mine", "mine too"), (Read(Shared), Read(Other)));
    }

    [Fact]
    public async Task ARemovalCutOffAfterAFileStuck_StillOwesItsOriginal()
    {
        await Install();
        var session = RemovedMods.Begin(_install, Now!.Name, RemovalKind.AppInstalled, Now);
        foreach (var file in new[] { A, Other })
        {
            session.MoveFileIn(Full(file), file);
            session.Note(file, RemovalOutcome.Moved);
        }
        session.Note(Shared, RemovalOutcome.Failed);
        session.Save();

        Service().RecoverInterruptedInstalls(_install);
        Assert.Equal(("the mod's", "mine too"), (Read(Shared), Read(Other)));

        await Remove();

        Assert.Equal(("mine", "mine too"), (Read(Shared), Read(Other)));
    }
}
