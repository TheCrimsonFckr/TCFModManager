using System.Diagnostics;
using System.Net;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

//
// OPEN-103 S17: guards that could be taken out without a test noticing. Not run beside other tests:
// some of these start a program with SPT's name.
//
[Collection(InstallGateCollection.Name)]
public class SafetyGuardTests : IDisposable
{
    private const string Client = "BepInEx/plugins/Mod/mod.dll";
    private const string Server = "SPT/user/mods/ModServer/server.dll";
    private const string ServerInArchive = "user/mods/ModServer/server.dll";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "tcfmm-guards-" + Guid.NewGuid().ToString("N"));
    private readonly string _install;
    private readonly ModInstallManifestService _manifest;
    private readonly InstallTarget _mod = new(886_001, false, "Mod", null, null, null);
    private readonly List<Process> _started = [];

    public SafetyGuardTests()
    {
        _install = Path.Combine(_root, "install");
        Write("EscapeFromTarkov.exe", "game");
        Write("SPT/SPT.Server.exe", "server");
        _manifest = new ModInstallManifestService(Path.Combine(_root, "installedMods.json"));
    }

    public void Dispose()
    {
        foreach (var process in _started)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            process.WaitForExit();
            process.Dispose();
        }

        try { Directory.Delete(_root, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private string Full(string relative) => Path.Combine(_install, relative.Replace('/', Path.DirectorySeparatorChar));

    private void Write(string relative, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full(relative))!);
        File.WriteAllText(Full(relative), content);
    }

    private string Read(string relative) => File.ReadAllText(Full(relative));

    private InstalledModRecord? Record => _manifest.Load().Find(_mod.Id, false);

    // A shell under SPT's name, waiting for input that never comes.
    private void Start(string relative)
    {
        var path = Full(relative) + (OperatingSystem.IsWindows() ? ".exe" : "");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.Copy(OperatingSystem.IsWindows() ? Path.Combine(Environment.SystemDirectory, "cmd.exe") : "/bin/sh", path, overwrite: true);

        _started.Add(Process.Start(new ProcessStartInfo(path)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
        })!);
    }

    private void StartServer() => Start("SPT/SPT.Server");

    private sealed class Archive(byte[] body, Action? whileDownloading) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            whileDownloading?.Invoke();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
        }
    }

    private ModInstallService Service(byte[]? archive = null, Action? whileDownloading = null) => new(
        new ModDownloadService(new HttpClient(new Archive(archive ?? [], whileDownloading))),
        _manifest,
        configCarryOver: new ConfigCarryOver(new ConfigBaselineStore(Path.Combine(_root, "baselines")), Path.Combine(_root, "legacy")),
        removedMods: new RemovedMods(() => RemovedModsRetention.UntilCleared),
        uninstalledMods: new UninstalledModStore(Path.Combine(_root, "uninstalledMods.json")));

    private Task<ModInstallResult> Install(
        string version, (string, string)[] files, Action? whileDownloading = null, IProgress<ModInstallProgress>? status = null) =>
        Service(ArchiveFileTests.Zip(files), whileDownloading).InstallAsync(
            _mod, new ModVersion { Id = 1, Version = version, Link = "https://example.test/a" }, _install, status);

    // Every file in the install apart from the program standing in for SPT.
    private string[] OnDisk() =>
    [
        .. Directory.EnumerateFiles(_install, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(_install, f).Replace('\\', '/'))
            .Where(f => !Path.GetFileName(f).StartsWith("SPT.Server", StringComparison.Ordinal) && !Path.GetFileName(f).StartsWith("EscapeFromTarkov", StringComparison.Ordinal))
            .Select(f => $"{f} = {Read(f)}")
            .Order(StringComparer.Ordinal),
    ];

    private static InstalledMod OnDiskMod(string folder, bool disabled) =>
        new() { Name = "Mod", Target = InstalledModTarget.Client, FolderPath = folder, IsDisabled = disabled };

    // ---- SPT running ----

    [Theory]
    [InlineData("remove")]
    [InlineData("remove a hand-installed one")]
    [InlineData("disable")]
    [InlineData("enable")]
    [InlineData("undo a removal")]
    [InlineData("undo a disable")]
    [InlineData("go back a version")]
    [InlineData("sort out a duplicate")]
    [InlineData("apply a list")]
    public async Task WhileTheServerRunsFromTheInstall_NothingInItChanges(string change)
    {
        await Install("1.0.0", [(Client, "v1"), (ServerInArchive, "s1")]);
        await Install("2.0.0", [(Client, "v2"), (ServerInArchive, "s2")]);
        Write("BepInEx/plugins/Hand/hand.dll", "by hand");
        Write("BepInEx/plugins.disabled/Off/off.dll", "off");
        Write("BepInEx/plugins/Twice/t.dll", "on");
        Write("BepInEx/plugins.disabled/Twice/t.dll", "off");
        Write("BepInEx/plugins/Gone/gone.dll", "gone");
        var removal = Service().RemoveHandInstalled([Full("BepInEx/plugins/Gone")], _install, "Gone")!;
        var replaced = RemovedMods.LatestReplaced(_install, _mod.Id, false, "2.0.0")!.Value.Folder;
        var modFolder = Full("BepInEx/plugins/Mod");
        var record = Record!;
        var before = OnDisk();

        StartServer();
        ModInstallException? refused = null;
        IReadOnlyList<string>? running = null;

        try
        {
            switch (change)
            {
                case "remove": await Service().UninstallAsync(_install, record); break;
                case "remove a hand-installed one": Service().RemoveHandInstalled([Full("BepInEx/plugins/Hand")], _install, "Hand"); break;
                case "disable": ModDisableService.Apply([OnDiskMod(modFolder, false)], disable: true, _install); break;
                case "enable": ModDisableService.Apply([OnDiskMod(Full("BepInEx/plugins.disabled/Off"), true)], disable: false, _install); break;
                case "undo a removal": Service().UndoRemoval(_install, removal); break;
                case "undo a disable": ModDisableService.Revert([new ModMove(modFolder, Full("BepInEx/plugins.disabled/Off"))], _install); break;
                case "go back a version": Service().RevertUpdate(_install, record, replaced); break;
                case "sort out a duplicate":
                    ModDisableService.ResolveDuplicate(_install,
                        new ModDuplicatePair(OnDiskMod(Full("BepInEx/plugins/Twice"), false), OnDiskMod(Full("BepInEx/plugins.disabled/Twice"), true)),
                        keepEnabled: true, DateTimeOffset.UtcNow);
                    break;
                case "apply a list":
                    var off = new ModListCandidate { Name = "Mod", ModId = _mod.Id, Version = "2.0.0", Folders = ["mod"], Entries = [OnDiskMod(modFolder, false)] };
                    var plan = new ModListPlan
                    {
                        ListId = Guid.NewGuid(), ListName = "Empty", Policy = ModListPolicy.Exclusive,
                        Actions = [new ModListAction { Kind = ModListActionKind.Disable, Name = "Mod", Installed = off }],
                    };
                    var result = await ModListApplier.ApplyAsync(plan, [off], (_, _) => Task.FromResult(ModListFetchOutcome.Empty),
                        new ModListApplyOptions { InstallPath = _install });
                    Assert.Equal(ModListStop.InstallInUse, result.Stopped);
                    running = result.Running;
                    break;
            }
        }
        catch (ModInstallException ex)
        {
            refused = ex;
            running = ex.Running;
        }

        if (change != "apply a list") Assert.Equal(ModInstallFailure.InstallInUse, refused?.Reason);
        Assert.Equal(["SPT.Server.exe"], running);
        Assert.Equal(before, OnDisk());
    }

    [Fact]
    public async Task AServerRunningFromAnotherInstallIsNoReasonToRefuse()
    {
        await Install("1.0.0", [(Client, "v1")]);
        Start("../another/SPT/SPT.Server");

        await Service().UninstallAsync(_install, Record!);

        Assert.False(File.Exists(Full(Client)));
    }

    [Theory]
    [InlineData("SPT/SPT.Server", "SPT.Server.exe")]
    [InlineData("EscapeFromTarkov", "EscapeFromTarkov.exe")]
    public async Task SptStartedDuringTheDownloadStopsTheUpdateBeforeItChangesAnything(string started, string named)
    {
        await Install("1.0.0", [(Client, "v1"), (ServerInArchive, "s1")]);

        var refused = await Assert.ThrowsAsync<ModInstallException>(() =>
            Install("2.0.0", [(Client, "v2"), (ServerInArchive, "s2")], whileDownloading: () => Start(started)));

        Assert.Equal(ModInstallFailure.InstallInUse, refused.Reason);
        Assert.Equal([named], refused.Running);
        Assert.Equal(("v1", "s1"), (Read(Client), Read(Server)));
        Assert.Equal(("1.0.0", false), (Record!.Version, Record.Incomplete));
    }

    [Fact]
    public async Task AClientOnlyModStillGoesInWhileTheServerRuns()
    {
        StartServer();

        await Install("1.0.0", [(Client, "v1")]);

        Assert.Equal("v1", Read(Client));
    }

    [Fact]
    public async Task ACutOffRemovalWaitsForSptToClose()
    {
        await Install("1.0.0", [(Client, "v1"), (ServerInArchive, "s1")]);
        RemovedMods.Begin(_install, "Mod", RemovalKind.AppInstalled, Record).MoveFileIn(Full(Client), Client);
        StartServer();

        Assert.Empty(Service().RecoverInterruptedInstalls(_install));
        Assert.False(Record!.Incomplete);

        _started[0].Kill(entireProcessTree: true);
        _started[0].WaitForExit();

        Assert.Equal(["Mod"], Service().RecoverInterruptedInstalls(_install));
        Assert.True(Record!.Incomplete);
    }

    // ---- What an install and a removal leave in the record ----

    // Files that can't be moved: open on Windows, in a read-only folder elsewhere.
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

    private const string Kept = "BepInEx/plugins/Mod/held/old.dll";

    [Fact]
    public async Task AnUpdateThatWentInKeepsTheOldFilesItCouldNotMoveOnTheRecord()
    {
        await Install("1.0.0", [(Client, "v1"), (Kept, "old")]);

        using (new Stuck(Full(Kept))) await Install("2.0.0", [(Client, "v2")]);

        Assert.Equal(("v2", "old"), (Read(Client), Read(Kept)));
        Assert.Equal([Kept, Client], Record!.Files.Order(StringComparer.Ordinal));
        Assert.Equal(("2.0.0", true), (Record.Version, Record.Incomplete));

        await Service().UninstallAsync(_install, Record!);
        Assert.False(File.Exists(Full(Kept)));
        Assert.Null(Record);
    }

    [Fact]
    public async Task ARemovalKeepsTheFilesItCouldNotMoveOnTheRecord()
    {
        await Install("1.0.0", [(Client, "v1"), (Kept, "old")]);

        using (new Stuck(Full(Kept))) await Service().UninstallAsync(_install, Record!);

        Assert.False(File.Exists(Full(Client)));
        Assert.Equal([Kept], Record!.Files);
        Assert.True(Record.Incomplete);

        await Service().UninstallAsync(_install, Record!);
        Assert.False(File.Exists(Full(Kept)));
        Assert.Null(Record);
    }

    // Each file is blocked in turn, so whichever goes in first, one of the two runs has placed the other.
    [Fact]
    public async Task AnInstallThatStopsPartWayKeepsWhatItPlacedOnTheRecord()
    {
        string[] files = ["BepInEx/plugins/Mod/a.dll", "BepInEx/plugins/Mod/z.dll"];
        var placed = 0;

        foreach (var blocked in files)
        {
            var other = files.Single(f => f != blocked);
            Write(blocked + "/a folder where the file goes.txt", "in the way");

            var failure = await Assert.ThrowsAsync<ModInstallException>(() => Install("1.0.0", [(files[0], "new"), (files[1], "new")]));

            Assert.Equal(ModInstallFailure.PartlyInstalled, failure.Reason);
            Assert.True(Record!.Incomplete);
            Assert.Equal(File.Exists(Full(other)) ? [other] : [], Record.Files);
            placed += Record.Files.Count;

            Directory.Delete(Full("BepInEx/plugins/Mod"), recursive: true);
            _manifest.Change(m => m.Mods.Clear());
        }

        Assert.Equal(1, placed);
    }

    // ---- Links in an archive ----

    // Neither extractor makes links today, so the link is put into the extracted files by hand.
    private sealed class LinkInTheExtractedFiles(string install, string elsewhere) : IProgress<ModInstallProgress>
    {
        public void Report(ModInstallProgress value)
        {
            if (value.Stage != ModInstallStage.Extracting) return;

            var plugins = Path.Combine(Assert.Single(Directory.GetDirectories(Path.Combine(install, ModInstallService.WorkFolderName))), "extracted", "BepInEx", "plugins");
            if (Directory.Exists(plugins)) return;

            Directory.CreateDirectory(plugins);
            Directory.CreateSymbolicLink(Path.Combine(plugins, "Linked"), elsewhere);
        }
    }

    [Fact]
    public async Task AnArchiveThatHoldsALinkIsRefusedBeforeAnythingChanges()
    {
        var elsewhere = Path.Combine(_root, "elsewhere");
        Directory.CreateDirectory(elsewhere);
        File.WriteAllText(Path.Combine(elsewhere, "precious.txt"), "keep me");
        await Install("1.0.0", [(Client, "v1")]);

        var refused = await Assert.ThrowsAsync<ModInstallException>(() =>
            Install("2.0.0", [(Client, "v2")], status: new LinkInTheExtractedFiles(_install, elsewhere)));

        Assert.Equal(ModInstallFailure.ArchiveContainsLink, refused.Reason);
        Assert.Equal("v1", Read(Client));
        Assert.Equal("1.0.0", Record!.Version);
        Assert.False(Path.Exists(Full("BepInEx/plugins/Linked")));
        Assert.True(File.Exists(Path.Combine(elsewhere, "precious.txt")));
    }

    // ---- Undo ----

    [Fact]
    public async Task UndoLeavesAFolderThatTookAFilesPlace()
    {
        await Install("1.0.0", [(Client, "v1")]);
        var removal = await Service().UninstallAsync(_install, Record!);
        Write(Client + "/inside.txt", "something new");

        var undo = Service().UndoRemoval(_install, removal.HoldingFolder!);

        Assert.Equal([Client], undo.Blocked);
        Assert.Equal("something new", Read(Client + "/inside.txt"));
        Assert.True(File.Exists(Path.Combine(removal.HoldingFolder!, RemovedMods.FilesFolder, Client)));
    }

    // ---- The app's own update ----

    [Theory]
    [InlineData(200 * 1024, AppUpdateFailure.StagedBuildTooSmall)]
    [InlineData(0, AppUpdateFailure.StagedBuildTooSmall)]
    [InlineData(2 * 1024 * 1024, null)]
    public async Task ABuildFarTooSmallToBeTheAppIsRefused(int size, AppUpdateFailure? expected)
    {
        var body = ArchiveFileTests.Zip(("TCFModManager/TCFModManager.exe", new string('x', size)));
        var installer = new AppUpdateInstaller(new ModDownloadService(new HttpClient(new Archive(body, null))));

        try
        {
            var problem = await Xunit.Record.ExceptionAsync(() => installer.PrepareAsync(new AppUpdateInfo
            {
                CurrentVersion = "2.0.3", LatestVersion = "2.1.0", DownloadUrl = "https://example.test/app",
                ChangeKind = VersionChangeKind.Minor, ModPageUrl = "https://example.test/page",
            }));

            Assert.Equal(expected, (problem as AppUpdateException)?.Reason);
            if (expected is null) Assert.Null(problem);
        }
        finally
        {
            AppUpdateInstaller.ClearWorkingFiles();
        }
    }
}
