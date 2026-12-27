using System.Diagnostics;
using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

// Runs where the script's own PowerShell is: Windows, or a pwsh on PATH.
public sealed class PowerShellFactAttribute : FactAttribute
{
    public static string? Shell { get; } = OperatingSystem.IsWindows()
        ? "powershell.exe"
        : (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(d => Path.Combine(d, "pwsh")).FirstOrDefault(File.Exists);

    public PowerShellFactAttribute()
    {
        if (Shell is null) Skip = "no PowerShell here";
    }
}

//
// OPEN-103 S13: an app update that didn't go through is reported, its download is kept, and the app comes back.
//
public class AppUpdateInstallerTests : IDisposable
{
    private readonly string _app = Path.Combine(Path.GetTempPath(), "tcfmm app [1] " + Guid.NewGuid().ToString("N"));

    private string Update => Path.Combine(_app, ".tcfmmUpdate");
    private string Payload => Path.Combine(Update, "payload");
    private string Exe => Path.Combine(_app, "TCFModManager.exe");
    private string Log => Path.Combine(Update, "apply-update.log");

    public AppUpdateInstallerTests() => Directory.CreateDirectory(Payload);

    public void Dispose()
    {
        try { Directory.Delete(_app, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void Staged(string version, string? outcome = null)
    {
        File.WriteAllText(Path.Combine(Payload, "TCFModManager.exe"), "new");
        AppUpdateInstaller.MarkPending(Update, version);
        File.WriteAllText(Log, "15:18:02 waiting\n");
        if (outcome is not null) File.WriteAllText(Path.Combine(Update, "outcome.txt"), outcome);
    }

    // ---- At the next start ----

    [Theory]
    [InlineData("copy-failed")]
    [InlineData("still-running")]
    [InlineData(null)]
    public void AnUpdateThatDidNotGoThroughIsReported_AndItsDownloadKept(string? outcome)
    {
        Staged("2.1.0", outcome);

        var unfinished = AppUpdateInstaller.Sweep(Update, "2.0.3");

        Assert.NotNull(unfinished);
        Assert.True(unfinished.IsNew);
        Assert.Equal(
            (AppUpdateFailure.NotFinished, "2.1.0", Payload, outcome),
            (unfinished.Problem.Reason, unfinished.Problem.Version, unfinished.Problem.Folder, unfinished.Problem.Outcome));
        Assert.True(File.Exists(Path.Combine(Payload, "TCFModManager.exe")));
    }

    [Fact]
    public void ALaterStartStillKnowsAboutIt_ButItIsNoLongerNew()
    {
        Staged("2.1.0", "copy-failed");
        AppUpdateInstaller.Sweep(Update, "2.0.3");

        var again = AppUpdateInstaller.Sweep(Update, "2.0.3");

        Assert.NotNull(again);
        Assert.False(again.IsNew);
        Assert.Equal(("2.1.0", "copy-failed"), (again.Problem.Version, again.Problem.Outcome));
        Assert.True(Directory.Exists(Payload));
    }

    [Theory]
    [InlineData("2.1.0", "applied")]
    [InlineData("2.1.0", null)]
    [InlineData("2.1.1", "copy-failed")]
    [InlineData("2.0.3", "applied")]
    public void AnUpdateThatWentThrough_OrWasFinishedByHand_IsClearedAway(string running, string? outcome)
    {
        Staged("2.1.0", outcome);

        Assert.Null(AppUpdateInstaller.Sweep(Update, running));
        Assert.False(Directory.Exists(Update));
    }

    [Fact]
    public void LeftoversFromAnOlderBuildsUpdateAreClearedAway()
    {
        File.WriteAllText(Path.Combine(Payload, "TCFModManager.exe"), "new");
        File.WriteAllText(Log, "15:18:02 update applied\n");

        Assert.Null(AppUpdateInstaller.Sweep(Update, "2.1.0"));
        Assert.False(Directory.Exists(Update));
    }

    [Fact]
    public void WithItsDownloadGoneThereIsNothingToReport()
    {
        Staged("2.1.0", "copy-failed");
        Directory.Delete(Payload, recursive: true);

        Assert.Null(AppUpdateInstaller.Sweep(Update, "2.0.3"));
        Assert.False(Directory.Exists(Update));
    }

    // ---- Starting the script ----

    private static ProcessStartInfo Command(string windows, string unix)
    {
        var start = new ProcessStartInfo { UseShellExecute = false, CreateNoWindow = true, FileName = OperatingSystem.IsWindows() ? "cmd.exe" : "/bin/sh" };
        start.ArgumentList.Add(OperatingSystem.IsWindows() ? "/c" : "-c");
        start.ArgumentList.Add(OperatingSystem.IsWindows() ? windows : unix);
        return start;
    }

    [Fact]
    public async Task AScriptThatIsNotAllowedToRunIsAFailure_SoTheAppStaysOpen()
    {
        var clock = Stopwatch.StartNew();

        var problem = await Assert.ThrowsAsync<AppUpdateException>(() =>
            AppUpdateInstaller.StartScriptAsync(Command("exit 3", "exit 3"), Log, Payload, TimeSpan.FromSeconds(30)));

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20));
        Assert.Equal((AppUpdateFailure.UpdaterWouldNotStart, Payload), (problem.Reason, problem.Folder));
    }

    [Fact]
    public async Task AScriptThatNeverGetsGoingIsStoppedAndIsAFailure()
    {
        var clock = Stopwatch.StartNew();

        var problem = await Assert.ThrowsAsync<AppUpdateException>(() =>
            AppUpdateInstaller.StartScriptAsync(Command("ping -n 30 127.0.0.1 >nul", "sleep 30"), Log, Payload, TimeSpan.FromSeconds(1)));

        Assert.Equal(AppUpdateFailure.UpdaterWouldNotStart, problem.Reason);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20));
    }

    // ---- The script itself ----

    private async Task<string> RunScriptAsync(int processId, string? robocopyDirectory, int waitSeconds = 60)
    {
        var script = Path.Combine(Update, "apply-update.ps1");
        File.WriteAllText(script, AppUpdateInstaller.ApplyScript);

        var start = new ProcessStartInfo { UseShellExecute = false, CreateNoWindow = true, FileName = PowerShellFactAttribute.Shell! };
        foreach (var argument in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, "-ProcessId", $"{processId}", "-WaitSeconds", $"{waitSeconds}" })
            start.ArgumentList.Add(argument);
        if (robocopyDirectory is not null)
            start.Environment["PATH"] = robocopyDirectory + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");

        using var process = Process.Start(start)!;
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(90));
        return File.ReadAllText(Log);
    }

    // Something that starts and ends by itself, padded with a mark that says which build it is.
    private void Build(string path, string mark)
    {
        if (OperatingSystem.IsWindows())
        {
            File.Copy(Path.Combine(Environment.SystemDirectory, "where.exe"), path, overwrite: true);
            File.AppendAllText(path, mark);
            return;
        }

        File.WriteAllText(path, $"#!/bin/sh\n# {mark}");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private static bool Is(string path, string mark) => File.ReadAllText(path).EndsWith(mark, StringComparison.Ordinal);

    // A robocopy that copies one file and then gives exitCode. Null on Windows for one that works: the real one.
    private string? Robocopy(int exitCode)
    {
        if (OperatingSystem.IsWindows() && exitCode < 8) return null;

        var folder = Path.Combine(_app, "tools");
        Directory.CreateDirectory(folder);
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllText(Path.Combine(folder, "robocopy.cmd"), $"@echo partial>\"%~2\\TCFModManager.exe\"\r\n@exit /b {exitCode}\r\n");
            return folder;
        }

        var path = Path.Combine(folder, "robocopy");
        File.WriteAllText(path, exitCode < 8
            ? $"#!/bin/sh\ncp -rp \"$1\"/. \"$2\"/\nexit {exitCode}\n"
            : $"#!/bin/sh\nprintf partial > \"$2/TCFModManager.exe\"\nprintf partial > \"$2/added.pdb\"\nexit {exitCode}\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return folder;
    }

    private static int GoneProcess()
    {
        using var process = Process.Start(Command("exit 0", "exit 0"))!;
        process.WaitForExit();
        return process.Id;
    }

    private void Installed()
    {
        Build(Exe, "old build");
        Build(Path.Combine(Payload, "TCFModManager.exe"), "new build");
        File.WriteAllText(Path.Combine(Payload, "added.pdb"), "added");
        Directory.CreateDirectory(Path.Combine(_app, "data"));
        File.WriteAllText(Path.Combine(_app, "data", "settings.json"), "{}");
        AppUpdateInstaller.MarkPending(Update, "2.1.0");
    }

    [PowerShellFact]
    public async Task TheScriptPutsTheNewBuildInAndStartsIt()
    {
        Installed();

        var log = await RunScriptAsync(GoneProcess(), Robocopy(1));

        Assert.True(Is(Exe, "new build"), log);
        Assert.True(File.Exists(Path.Combine(_app, "added.pdb")));
        Assert.True(File.Exists(Path.Combine(_app, "data", "settings.json")));
        Assert.Contains("started the app", log);
        Assert.Null(AppUpdateInstaller.Sweep(Update, "2.1.0"));
    }

    [PowerShellFact]
    public async Task ACopyThatFailsPartWayPutsTheOldBuildBackAndStartsIt()
    {
        Installed();

        var log = await RunScriptAsync(GoneProcess(), Robocopy(16));

        Assert.True(Is(Exe, "old build"), log);
        Assert.False(File.Exists(Path.Combine(_app, "added.pdb")));
        Assert.Contains("started the app", log);
        Assert.Equal("copy-failed", AppUpdateInstaller.Sweep(Update, "2.0.3")?.Problem.Outcome);
        Assert.True(Is(Path.Combine(Payload, "TCFModManager.exe"), "new build"));
    }

    [PowerShellFact]
    public async Task AnOldCopyThatNeverExitsIsStopped_AndTheUpdateGoesAhead()
    {
        Installed();
        using var hung = Process.Start(Command("ping -n 60 127.0.0.1 >nul", "exec sleep 60"))!;

        var log = await RunScriptAsync(hung.Id, Robocopy(1), waitSeconds: 1);

        Assert.True(hung.WaitForExit(5000));
        Assert.True(Is(Exe, "new build"), log);
        Assert.Contains("started the app", log);
    }
}
