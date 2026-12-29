using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;

using TCFModManager.Core.Models;

namespace TCFModManager.Core.Services;

//
// A problem the user can act on - out of disk, a read-only app folder, a release that isn't
// packaged the way this app's own releases are. Distinct from network/API failures, which surface
// as the exception types the rest of the app already handles.
//
// Each case names what went wrong and nothing more. The sentence the user reads - and the "do this
// instead" half of it, which is the part that actually helps - is composed in the App layer, where
// the rest of this app's wording lives.
//
public enum AppUpdateFailure
{
    // sp-mod.com lists the release but has no file attached to it. Carries Version.
    NoDownloadFile,

    // What came down isn't a readable zip. Carries nothing.
    DownloadNotReadable,

    // The extracted release has no exe where a release of this app has one. Carries Version, ExeName.
    ReleaseMissingExe,

    // The staged payload has no exe in it. Carries ExeName.
    StagedBuildMissingExe,

    // The staged exe is far too small to be a real build. Carries ExeName, StagedExeBytes.
    StagedBuildTooSmall,

    // powershell.exe wouldn't start. Carries Folder - the staged payload, which is still there and
    // can still be copied over by hand.
    UpdaterWouldNotStart,

    // The app can't write to its own folder. Carries Folder - the app folder.
    AppFolderNotWritable,

    // Carries DriveName, RequiredBytes, AvailableBytes.
    NotEnoughFreeSpace,

    // Under Wine: the staged build couldn't be copied over the running one. Everything already
    // copied was put back. Carries Folder - the staged payload, left for a copy by hand.
    SwapFailed,

    // Under Wine: the new build is in place but wouldn't start. Carries Folder - the app folder.
    RestartFailed,

    // Found at startup: the last update never went in, and this is still the old build. Carries Version,
    // Folder - the staged payload, left for a copy by hand - and Outcome.
    NotFinished,
}

//
// The values are init-only and nullable because which of them is filled depends on Reason - see
// the comment on each case for what to expect. Message is the reason name, for the log and the
// debugger; it is not shown to anyone.
//
public sealed class AppUpdateException(AppUpdateFailure reason, Exception? inner = null)
    : Exception(reason.ToString(), inner)
{
    public AppUpdateFailure Reason { get; } = reason;

    public string? Version { get; init; }

    public string? ExeName { get; init; }

    // Whichever folder the failure is about - the app folder, or the staged payload.
    public string? Folder { get; init; }

    public string? DriveName { get; init; }

    // What the apply script last said, null when it never got that far. For the log and a problem report.
    public string? Outcome { get; init; }

    public long? StagedExeBytes { get; init; }

    public long? RequiredBytes { get; init; }

    public long? AvailableBytes { get; init; }
}

// IsNew is false once an earlier start has reported it.
public sealed record UnfinishedAppUpdate(AppUpdateException Problem, bool IsNew);

//
// Downloads a published release of this app from sp-mod.com and swaps it in over the running copy.
//
// A running exe can't overwrite itself, so the replacement is done from outside the process:
//
//   1. PrepareAsync downloads the release zip - the very same file the mod page's Download button
//      serves - and extracts it into ".tcfmmUpdate\payload" next to the exe, checking that what
//      came out actually looks like a TCF Mod Manager build before going any further.
//   2. LaunchApplyScriptAsync writes a small PowerShell script into that folder and starts it, then the
//      app shuts itself down normally.
//   3. The script waits for this process to exit, moves the files being replaced aside, copies the
//      new ones into the app folder, and starts the app again. If any of that fails it puts the old
//      files back and starts the old build, and the next SweepAfterStartup reports it.
//
// The copy is deliberately additive (robocopy /E, never /MIR): Data\ and Staging\ sit in the same
// folder as the exe, and a mirror copy would delete the user's saved SPT path, install history,
// kept mod configs and config backups along with the old build.
//
public sealed class AppUpdateInstaller(ModDownloadService downloads)
{
    private const string ExeName = "TCFModManager.exe";
    private const string ScriptName = "apply-update.ps1";
    private const string LogName = "apply-update.log";
    private const string PendingName = "pending.txt";
    private const string OutcomeName = "outcome.txt";
    private const string Applied = "applied";
    private const string ReportedMark = "reported";
    private const string PayloadFolderName = "payload";
    private const string ReplacedFolderName = "replaced";
    private const string ExtractedFolderName = "extracted";
    private const string AfterUpdateArgument = "--after-update";

    private static readonly TimeSpan ScriptStartTimeout = TimeSpan.FromSeconds(30);

    // Hidden, and a sibling of Data\/Staging\ rather than a temp folder, so the swap never has to
    // cross a volume boundary and the whole app folder stays self-contained.
    public static string UpdateDirectory { get; } = Path.Combine(AppContext.BaseDirectory, ".tcfmmUpdate");

    private static string AppDirectory => AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);

    public static string PayloadDirectory => Path.Combine(UpdateDirectory, PayloadFolderName);

    private static string ReplacedDirectory => Path.Combine(UpdateDirectory, ReplacedFolderName);

    // The version the last swap was for, until SweepAfterStartup clears it away.
    public static string? PendingVersion => ReadPending(UpdateDirectory);

    internal static string? ReadPending(string updateDirectory)
    {
        try
        {
            var path = Path.Combine(updateDirectory, PendingName);
            return File.Exists(path) ? File.ReadLines(path).FirstOrDefault()?.Trim() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // The last update, when it never went in. Set by SweepAfterStartup.
    public static UnfinishedAppUpdate? Unfinished { get; private set; }

    //
    // Called once at startup. Reports the outcome of a previous update attempt into the app's own
    // log - the apply script runs after this process is gone, so its log is the only record of what
    // happened - and clears out the leftovers, except the staged build of an update that didn't go in.
    //
    public static void SweepAfterStartup() => Unfinished = Sweep(UpdateDirectory, AppVersion.Current);

    internal static UnfinishedAppUpdate? Sweep(string updateDirectory, string running)
    {
        try
        {
            if (!Directory.Exists(updateDirectory)) return null;

            var payload = Path.Combine(updateDirectory, PayloadFolderName);
            var unfinished = Directory.Exists(payload) ? FindUnfinished(updateDirectory, payload, running) : null;

            LogScript(updateDirectory, unfinished is null ? LogLevel.Info : LogLevel.Warn);
            foreach (var zip in Directory.EnumerateFiles(updateDirectory, "*.zip")) File.Delete(zip);

            if (unfinished is not null)
            {
                AppLog.Warn("AppUpdate", $"{unfinished.Problem.Version} was not applied ({unfinished.Problem.Outcome ?? "the script never finished"}), "
                    + $"still {running}; the new build is kept in {payload}");
                if (unfinished.IsNew) File.AppendAllLines(Path.Combine(updateDirectory, PendingName), [ReportedMark]);
                return unfinished;
            }

            Clear(updateDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Debug("AppUpdate", $"couldn't fully sweep {updateDirectory}: {ex.Message}");
        }

        return null;
    }

    private static UnfinishedAppUpdate? FindUnfinished(string updateDirectory, string payload, string running)
    {
        var pendingPath = Path.Combine(updateDirectory, PendingName);
        if (!File.Exists(pendingPath)) return null;

        var pending = File.ReadAllLines(pendingPath);
        if (pending.Length == 0 || pending[0].Trim() is not { Length: > 0 } version) return null;

        var outcomePath = Path.Combine(updateDirectory, OutcomeName);
        var outcome = File.Exists(outcomePath) ? File.ReadAllText(outcomePath).Trim() : null;
        if (outcome == Applied || IsAtLeast(running, version)) return null;

        return new UnfinishedAppUpdate(
            new AppUpdateException(AppUpdateFailure.NotFinished) { Version = version, Folder = payload, Outcome = outcome },
            IsNew: !pending.Contains(ReportedMark));
    }

    private static bool IsAtLeast(string running, string version) =>
        SemanticVersion.TryParse(running, out var now) && SemanticVersion.TryParse(version, out var wanted)
            ? now.Value.CompareTo(wanted.Value) >= 0
            : string.Equals(running, version, StringComparison.OrdinalIgnoreCase);

    private static void LogScript(string updateDirectory, LogLevel level)
    {
        var scriptLog = Path.Combine(updateDirectory, LogName);
        if (!File.Exists(scriptLog)) return;

        foreach (var line in File.ReadAllLines(scriptLog))
            if (!string.IsNullOrWhiteSpace(line))
                AppLog.Write(level, "AppUpdate", $"previous update: {line.Trim()}");

        File.Delete(scriptLog);
    }

    private static void Clear(string updateDirectory)
    {
        foreach (var folder in new[] { PayloadFolderName, ReplacedFolderName, ExtractedFolderName })
            if (Directory.Exists(Path.Combine(updateDirectory, folder))) Directory.Delete(Path.Combine(updateDirectory, folder), recursive: true);

        foreach (var file in new[] { PendingName, OutcomeName, ScriptName }) File.Delete(Path.Combine(updateDirectory, file));

        if (!Directory.EnumerateFileSystemEntries(updateDirectory).Any()) Directory.Delete(updateDirectory);
    }

    // Names the version about to go in, for the next start to check against.
    internal static void MarkPending(string updateDirectory, string version)
    {
        File.Delete(Path.Combine(updateDirectory, OutcomeName));
        File.WriteAllLines(Path.Combine(updateDirectory, PendingName), [version]);
    }

    //
    // Downloads and unpacks <paramref name="update"/>, leaving a verified new build in
    // PayloadDirectory. Progress runs 0.0-1.0 across the whole operation, with the download taking
    // the bulk of it since that's what the user is actually waiting on.
    //
    public async Task PrepareAsync(
        AppUpdateInfo update,
        IProgress<double>? progress = null,
        CancellationToken ct = default,
        IProgress<DownloadRetry>? retrying = null)
    {
        if (string.IsNullOrWhiteSpace(update.DownloadUrl))
            throw new AppUpdateException(AppUpdateFailure.NoDownloadFile) { Version = update.LatestVersion };

        EnsureAppFolderIsWritable();
        EnsureEnoughFreeSpace(update.DownloadSizeBytes);

        // Anything left from an abandoned attempt, so a half-extracted payload can never be mistaken
        // for a good one.
        ClearWorkingFiles();
        Directory.CreateDirectory(UpdateDirectory);

        var zipPath = Path.Combine(UpdateDirectory, $"TCF-ModManager-{Sanitize(update.LatestVersion)}.zip");
        var extractDirectory = Path.Combine(UpdateDirectory, ExtractedFolderName);

        AppLog.Info("AppUpdate", $"downloading {update.LatestVersion} from {update.DownloadUrl}");
        var downloadProgress = new Progress<double>(p => progress?.Report(p * 0.85));

        try
        {
            await downloads.DownloadRetryingAsync(update.DownloadUrl!, zipPath, downloadProgress, retrying, ct).ConfigureAwait(false);
        }
        catch (ModInstallException ex) when (ex.Reason == ModInstallFailure.DownloadIncomplete)
        {
            // Same thing from where the user stands as a zip that won't open, and this page has no
            // vocabulary of its own for a short transfer.
            throw new AppUpdateException(AppUpdateFailure.DownloadNotReadable, ex);
        }

        ct.ThrowIfCancellationRequested();
        progress?.Report(0.85);

        AppLog.Info("AppUpdate", $"extracting {new FileInfo(zipPath).Length / (1024 * 1024)}MB to {extractDirectory}");
        try
        {
            // A plain zip (the release is packaged with Compress-Archive), so the framework's own
            // extractor is both the fastest option and the one that already refuses entry paths
            // pointing outside the destination folder.
            await Task.Run(() => ZipFile.ExtractToDirectory(zipPath, extractDirectory), ct).ConfigureAwait(false);
        }
        catch (InvalidDataException ex)
        {
            throw new AppUpdateException(AppUpdateFailure.DownloadNotReadable, ex);
        }

        progress?.Report(0.95);

        var payloadSource = FindPayloadRoot(extractDirectory)
            ?? throw new AppUpdateException(AppUpdateFailure.ReleaseMissingExe)
            {
                Version = update.LatestVersion,
                ExeName = ExeName,
            };

        Directory.Move(payloadSource, PayloadDirectory);
        if (Directory.Exists(extractDirectory)) Directory.Delete(extractDirectory, recursive: true);
        File.Delete(zipPath);

        VerifyPayload();
        progress?.Report(1.0);
        AppLog.Info("AppUpdate", $"{update.LatestVersion} staged at {PayloadDirectory}");
    }

    //
    // Writes the apply script and starts it, returning once it is running. The caller must shut the
    // app down straight after - the script is already waiting on this process to exit, and stops it
    // after a minute.
    //
    public static async Task LaunchApplyScriptAsync(string version)
    {
        VerifyPayload();
        MarkPending(UpdateDirectory, version);

        var scriptPath = Path.Combine(UpdateDirectory, ScriptName);
        File.WriteAllText(scriptPath, ApplyScript, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        var startInfo = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            UseShellExecute = false,
            CreateNoWindow = true,

            // Never the app folder: holding it as a working directory would keep it busy while the
            // script is replacing files inside it.
            WorkingDirectory = Path.GetTempPath(),
        };

        // ArgumentList rather than a hand-built command line - the app folder can sit anywhere,
        // including a path with spaces in it, and this quotes each argument correctly. Invoking
        // powershell.exe directly (rather than a .cmd through cmd.exe) also avoids cmd's own
        // separate, much stranger quote-stripping rules.
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-ExecutionPolicy");
        startInfo.ArgumentList.Add("Bypass");
        startInfo.ArgumentList.Add("-File");
        startInfo.ArgumentList.Add(scriptPath);
        startInfo.ArgumentList.Add("-ProcessId");
        startInfo.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));

        AppLog.Info("AppUpdate", $"starting {ScriptName} to swap in the staged build and restart");
        AppLog.Flush();

        await StartScriptAsync(startInfo, Path.Combine(UpdateDirectory, LogName), PayloadDirectory, ScriptStartTimeout).ConfigureAwait(false);
    }

    // The script's first act is to write its log, so a log says it is running.
    internal static async Task StartScriptAsync(ProcessStartInfo startInfo, string scriptLog, string payload, TimeSpan timeout)
    {
        try
        {
            File.Delete(scriptLog);

            using var script = Process.Start(startInfo) ?? throw new InvalidOperationException("no process was started");
            var waited = Stopwatch.StartNew();

            while (!File.Exists(scriptLog))
            {
                if (script.HasExited) throw new InvalidOperationException($"{ScriptName} ended with exit code {script.ExitCode} before it began");

                if (waited.Elapsed >= timeout)
                {
                    script.Kill(entireProcessTree: true);
                    throw new TimeoutException($"{ScriptName} hadn't begun after {timeout.TotalSeconds:0}s");
                }

                await Task.Delay(100).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            throw new AppUpdateException(AppUpdateFailure.UpdaterWouldNotStart, ex) { Folder = payload };
        }
    }

    public static void ApplyInProcess(string version)
    {
        VerifyPayload();
        MarkPending(UpdateDirectory, version);
        LoadReferencedAssemblies();

        var placed = new List<string>();
        var movedAside = new List<(string Target, string Aside)>();

        AppLog.Info("AppUpdate", $"swapping in the staged build in-process from {PayloadDirectory}");

        try
        {
            foreach (var source in Directory.EnumerateFiles(PayloadDirectory, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(PayloadDirectory, source);
                var target = Path.Combine(AppDirectory, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);

                if (File.Exists(target))
                {
                    var aside = Path.Combine(ReplacedDirectory, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(aside)!);
                    if (File.Exists(aside)) File.Delete(aside);
                    File.Move(target, aside);
                    movedAside.Add((target, aside));
                }

                placed.Add(target);
                File.Copy(source, target);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("AppUpdate", $"in-process swap failed, putting the previous build back: {ex.Message}");
            RollBack(placed, movedAside);
            throw new AppUpdateException(AppUpdateFailure.SwapFailed, ex) { Folder = PayloadDirectory };
        }

        AppLog.Info("AppUpdate", $"swapped in {placed.Count} file(s), {movedAside.Count} replaced");
    }

    public static void StartUpdatedApp()
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = Path.Combine(AppDirectory, ExeName),
            UseShellExecute = false,
            WorkingDirectory = AppDirectory,
        };
        startInfo.ArgumentList.Add(AfterUpdateArgument);
        startInfo.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));

        AppLog.Info("AppUpdate", "starting the new build");
        AppLog.Flush();

        try
        {
            Process.Start(startInfo);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            throw new AppUpdateException(AppUpdateFailure.RestartFailed, ex) { Folder = AppDirectory };
        }
    }

    public static void WaitForPreviousCopy(IReadOnlyList<string> args)
    {
        var index = args.ToList().FindIndex(a => string.Equals(a, AfterUpdateArgument, StringComparison.OrdinalIgnoreCase));
        if (index < 0 || index + 1 >= args.Count) return;
        if (!int.TryParse(args[index + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var processId)) return;

        try
        {
            using var previous = Process.GetProcessById(processId);
            if (!previous.WaitForExit(TimeSpan.FromSeconds(60)))
                AppLog.Warn("AppUpdate", $"the previous build (PID {processId}) is still running after 60s");
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
    }

    private static void LoadReferencedAssemblies()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Queue<System.Reflection.Assembly>(AppDomain.CurrentDomain.GetAssemblies());
        foreach (var assembly in pending) seen.Add(assembly.GetName().Name ?? string.Empty);

        var failed = 0;
        while (pending.Count > 0)
        {
            foreach (var reference in pending.Dequeue().GetReferencedAssemblies())
            {
                if (reference.Name is null || !seen.Add(reference.Name)) continue;

                try
                {
                    pending.Enqueue(System.Reflection.Assembly.Load(reference));
                }
                catch (Exception ex) when (ex is FileNotFoundException or FileLoadException or BadImageFormatException)
                {
                    failed++;
                }
            }
        }

        AppLog.Info("AppUpdate", $"{AppDomain.CurrentDomain.GetAssemblies().Length} assemblies loaded before the swap ({failed} not found)");
    }

    private static void RollBack(List<string> placed, List<(string Target, string Aside)> movedAside)
    {
        foreach (var target in Enumerable.Reverse(placed))
        {
            try
            {
                if (File.Exists(target)) File.Delete(target);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("AppUpdate", $"couldn't remove {target} while rolling back: {ex.Message}");
            }
        }

        foreach (var (target, aside) in Enumerable.Reverse(movedAside))
        {
            try
            {
                File.Move(aside, target, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Error("AppUpdate", $"couldn't put {target} back from {aside}: {ex.Message}");
            }
        }
    }

    // Removes a staged update without applying it.
    public static void ClearWorkingFiles()
    {
        try
        {
            if (Directory.Exists(PayloadDirectory)) Directory.Delete(PayloadDirectory, recursive: true);

            var extractDirectory = Path.Combine(UpdateDirectory, ExtractedFolderName);
            if (Directory.Exists(extractDirectory)) Directory.Delete(extractDirectory, recursive: true);

            foreach (var name in new[] { PendingName, OutcomeName })
                if (File.Exists(Path.Combine(UpdateDirectory, name))) File.Delete(Path.Combine(UpdateDirectory, name));

            if (Directory.Exists(UpdateDirectory))
                foreach (var zip in Directory.EnumerateFiles(UpdateDirectory, "*.zip"))
                    File.Delete(zip);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Debug("AppUpdate", $"couldn't clear staged update files: {ex.Message}");
        }
    }

    //
    // The release zip roots its contents under a "TCFModManager\" folder, but this looks for the
    // exe rather than for that name: a release packaged flat, or under a differently-named folder,
    // still installs correctly, and anything with no exe in it at all is refused outright rather
    // than copied over a working install.
    //
    private static string? FindPayloadRoot(string extractDirectory)
    {
        if (File.Exists(Path.Combine(extractDirectory, ExeName))) return extractDirectory;

        return Directory
            .EnumerateDirectories(extractDirectory, "*", SearchOption.TopDirectoryOnly)
            .FirstOrDefault(d => File.Exists(Path.Combine(d, ExeName)));
    }

    private static void VerifyPayload()
    {
        var stagedExe = Path.Combine(PayloadDirectory, ExeName);
        if (!File.Exists(stagedExe))
            throw new AppUpdateException(AppUpdateFailure.StagedBuildMissingExe) { ExeName = ExeName };

        // A self-contained single-file build is upwards of 100MB. Anything in the low kilobytes is
        // a truncated download or a stub, and is not worth copying over a working install.
        var length = new FileInfo(stagedExe).Length;
        if (length < 1024 * 1024)
            throw new AppUpdateException(AppUpdateFailure.StagedBuildTooSmall)
            {
                ExeName = ExeName,
                StagedExeBytes = length,
            };
    }

    private static void EnsureAppFolderIsWritable()
    {
        var probe = Path.Combine(AppDirectory, $".tcfmm-write-test-{Guid.NewGuid():N}");
        try
        {
            File.WriteAllText(probe, string.Empty);
            File.Delete(probe);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AppUpdateException(AppUpdateFailure.AppFolderNotWritable, ex) { Folder = AppDirectory };
        }
    }

    private static void EnsureEnoughFreeSpace(long? downloadSizeBytes)
    {
        if (downloadSizeBytes is not > 0) return;

        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(AppDirectory)!);

            // The zip and the build extracted out of it are both on disk at once, and the build is
            // a good deal larger than the compressed download - four times the download size is a
            // comfortable margin over what that actually costs.
            var required = downloadSizeBytes.Value * 4;
            if (drive.AvailableFreeSpace >= required) return;

            throw new AppUpdateException(AppUpdateFailure.NotEnoughFreeSpace)
            {
                DriveName = drive.Name,
                RequiredBytes = required,
                AvailableBytes = drive.AvailableFreeSpace,
            };
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            // Couldn't read the drive - not a reason to block an update that would probably work.
            AppLog.Debug("AppUpdate", $"skipped the free-space check: {ex.Message}");
        }
    }

    private static string Sanitize(string version) =>
        string.Concat(version.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    //
    // Runs after this process has exited, so it can't use anything in the app. Every path it needs
    // is derived from its own location ($PSScriptRoot is the .tcfmmUpdate folder, whose parent is
    // the app folder), which means the only thing passed in is a process id - nothing that could be
    // mangled by quoting on the way across.
    //
    internal const string ApplyScript = """
        # TCF Mod Manager - applies a downloaded update once the app itself has exited.
        # Written and started by AppUpdateInstaller; not meant to be run by hand.
        param([Parameter(Mandatory = $true)][int]$ProcessId, [int]$WaitSeconds = 60)

        # Before the log is written, which is what tells the app this script is running.
        if ($ExecutionContext.SessionState.LanguageMode -ne 'FullLanguage') { exit 3 }

        $updateDir = $PSScriptRoot
        $payloadDir = [IO.Path]::Combine($updateDir, 'payload')
        $replacedDir = [IO.Path]::Combine($updateDir, 'replaced')
        $appDir = [IO.Path]::GetDirectoryName($updateDir)
        $exePath = [IO.Path]::Combine($appDir, 'TCFModManager.exe')
        $logPath = [IO.Path]::Combine($updateDir, 'apply-update.log')
        $outcomePath = [IO.Path]::Combine($updateDir, 'outcome.txt')

        function Write-Log([string]$message) {
            try { [IO.File]::AppendAllText($logPath, "$(Get-Date -Format 'HH:mm:ss') $message`r`n") } catch { }
        }

        function Write-Outcome([string]$outcome) {
            try { [IO.File]::WriteAllText($outcomePath, $outcome) } catch { Write-Log "couldn't write the outcome: $($_.Exception.Message)" }
        }

        function Start-App {
            $start = New-Object Diagnostics.ProcessStartInfo $exePath
            $start.UseShellExecute = $true
            $start.WorkingDirectory = $appDir
            $null = [Diagnostics.Process]::Start($start)
            Write-Log 'started the app'
        }

        function Move-File([string]$from, [string]$to) {
            for ($try = 1; ; $try++) {
                try { [IO.File]::Move($from, $to); return }
                catch {
                    if ($try -ge 6) { throw }
                    Write-Log "$from is in use, trying again"
                    Start-Sleep -Seconds 2
                }
            }
        }

        $aside = New-Object Collections.ArrayList
        $added = New-Object Collections.ArrayList

        function Restore-Previous {
            foreach ($path in @($added) + @($aside | ForEach-Object { $_.Path })) {
                try { [IO.File]::Delete($path) } catch { Write-Log "couldn't remove ${path}: $($_.Exception.Message)" }
            }
            foreach ($file in $aside) {
                try { Move-File $file.Aside $file.Path } catch { Write-Log "couldn't put $($file.Path) back: $($_.Exception.Message)" }
            }
            if (-not [IO.File]::Exists($exePath)) {
                try { [IO.File]::Copy([IO.Path]::Combine($payloadDir, 'TCFModManager.exe'), $exePath) }
                catch { Write-Log "there is no $exePath to start: $($_.Exception.Message)" }
            }
        }

        Write-Log "waiting for TCF Mod Manager (PID $ProcessId) to exit"
        $step = 'still-running'

        try {
            $running = Get-Process -Id $ProcessId -ErrorAction SilentlyContinue
            if ($running -and -not $running.WaitForExit($WaitSeconds * 1000)) {
                Write-Log "PID $ProcessId is still running after ${WaitSeconds}s - stopping it"
                $running.Kill()
                if (-not $running.WaitForExit(10000)) { throw "PID $ProcessId couldn't be stopped" }
            }

            # The exe's file handle can outlive the process by a moment.
            Start-Sleep -Milliseconds 750

            $step = 'copy-failed'
            Write-Log 'moving the files being replaced aside'
            if ([IO.Directory]::Exists($replacedDir)) { [IO.Directory]::Delete($replacedDir, $true) }
            foreach ($source in [IO.Directory]::GetFiles($payloadDir, '*', [IO.SearchOption]::AllDirectories)) {
                $relative = $source.Substring($payloadDir.Length + 1)
                $target = [IO.Path]::Combine($appDir, $relative)
                if (-not [IO.File]::Exists($target)) { $null = $added.Add($target); continue }

                $kept = [IO.Path]::Combine($replacedDir, $relative)
                $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($kept))
                Move-File $target $kept
                $null = $aside.Add([pscustomobject]@{ Path = $target; Aside = $kept })
            }

            Write-Log "copying the new build into $appDir"
            # /E and never /MIR: this lays the new build over the old one and leaves the rest of the
            # folder alone. /MIR would delete Data\ and Staging\ - the saved SPT path, install history,
            # kept mod configs and config backups all live alongside the exe.
            $output = & robocopy $payloadDir $appDir /E /R:5 /W:2 /NFL /NDL /NJH /NJS /NC /NS 2>&1
            $robocopyExit = $LASTEXITCODE
            foreach ($line in $output) { if ("$line".Trim()) { Write-Log "robocopy: $line" } }

            # Robocopy's exit code is a bitmask - 0-7 are all varieties of success, 8 and up is a real
            # failure. Not the 0-is-ok convention everything else uses.
            if ($robocopyExit -ge 8) { throw "robocopy failed (exit $robocopyExit)" }

            $step = 'start-failed'
            Write-Log "update applied (robocopy exit $robocopyExit)"
            Write-Outcome 'applied'
            Start-App
            exit 0
        }
        catch {
            Write-Log "update NOT applied ($step): $($_.Exception.Message) - restarting the existing version"
        }

        Restore-Previous
        Write-Outcome $step
        try { Start-App } catch { Write-Log "couldn't start the app: $($_.Exception.Message)" }
        exit 1
        """;
}
