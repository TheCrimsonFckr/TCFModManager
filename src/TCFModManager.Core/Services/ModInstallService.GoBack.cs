using TCFModManager.Core.Models;

namespace TCFModManager.Core.Services;

public sealed partial class ModInstallService
{
    // RemovedMods.Prune, keeping the old version of a mod whose update only went in part way.
    public int PruneRemoved(string installPath, DateTimeOffset now)
    {
        var manifest = manifestService.Snapshot();
        return _removed.Prune(installPath, now, log =>
            log is { Kind: RemovalKind.ReplacedByUpdate, Record: { } old }
            && manifest.Find(old.ModId, old.IsAddon) is { Incomplete: true });
    }

    //
    // Goes back to the version an update replaced, from the files the update's removal half held
    // (RemovedMods.LatestReplaced). The current version leaves the way an update's old one does, held
    // as ReplacedByUpdate, so going back can itself be gone back on. The record that returns keeps the
    // current one's list of the originals it replaced, so a later removal still puts them back. A path
    // something else now occupies is never overwritten: it is reported and stays held. The record stays
    // partly installed until every file is the older version's.
    //
    public UndoResult RevertUpdate(string installPath, InstalledModRecord current, string folder) =>
        InstallGate.Run(InstallWork.GoBack, current.Name, () => RevertUpdateInside(installPath, current, folder));

    private UndoResult RevertUpdateInside(string installPath, InstalledModRecord current, string folder)
    {
        EnsureRecordBelongsHere(current, installPath);
        if (manifestService.Load().Find(current.ModId, current.IsAddon) is { } fresh) current = fresh;

        EnsureInstallNotInUse(ModInstallAction.Undo, installPath);
        EnsureRecordBelongsHere(current, installPath);
        RecoverInterruptedInstalls(installPath);
        if (manifestService.Load().Find(current.ModId, current.IsAddon) is { } settled) current = settled;

        var log = RemovedMods.ReadLog(folder);
        if (log is not { Kind: RemovalKind.ReplacedByUpdate, Undone: false, Record: { } old }
            || old.ModId != current.ModId || old.IsAddon != current.IsAddon
            || !InstallStamp.Matches(log.InstallPath, installPath))
        {
            return new UndoResult(false, 0, []);
        }

        profileBackups?.BackupIfChanged(installPath, ProfileBackups.BeforeInstall, current.Name);

        return GoBackTo(installPath, current, folder, log, old);
    }

    private UndoResult GoBackTo(string installPath, InstalledModRecord current, string folder, RemovalLog log, InstalledModRecord old)
    {
        //
        // Settings changed since the update stay as they are; everything else about to come back is
        // "incoming", as an update's new files are: the current copies move out even if changed, and
        // stay recoverable.
        //
        var options = _options.Effective();
        var moved = log.Entries.Where(e => e.Outcome == RemovalOutcome.Moved).Select(e => e.Path).ToList();

        // Files of the older version that stayed when it went: still where they belong while the current
        // version has the same ones, and otherwise held by a later removal, in a folder of its own.
        var stayed = StayedWhenItWent(old, log);
        var neverLeft = stayed
            .Select(e => e.Path)
            .Where(p => old.FingerprintFor(p) is { } print && current.FingerprintFor(p) is { } now && SameFile(print, now))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var elsewhere = HeldElsewhere(installPath, old, stayed.Where(e => !neverLeft.Contains(e.Path)));

        var returning = moved.Concat(elsewhere.Where(f => f.Copy is not null).Select(f => f.Path)).ToList();
        var tuned = returning
            .Where(p => IsConfig(p, options))
            .Where(p =>
            {
                var full = Path.Combine(installPath, p.Replace('/', Path.DirectorySeparatorChar));
                return File.Exists(full) && current.FingerprintFor(p) is { } print && !print.Matches(full);
            })
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var incoming = returning.Where(p => !tuned.Contains(p)).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Files only the newer version replaced that are already back in their place.
        var alreadyBack = current.Overwrote
            .Where(o => !o.SameMod && IsOriginal(installPath, o))
            .Select(o => o.Path)
            .Except(old.Files.Concat(old.Overwrote.Select(o => o.Path)), StringComparer.OrdinalIgnoreCase);

        AppLog.Info("Undo", $"{old.Name}: going back to {old.Version} from {current.Version}");
        StartGoingBack(folder, log, current);

        var replaced = RemoveRecordedFiles(installPath, current, ConfigAction.Preserve,
            tuned.Concat(neverLeft).Concat(alreadyBack).ToHashSet(StringComparer.OrdinalIgnoreCase), incoming, RemovalKind.ReplacedByUpdate, CancellationToken.None,
            keepRecord: true);

        var changed = replaced.KeptChanged.Where(p => !old.Files.Contains(p, StringComparer.OrdinalIgnoreCase)).ToList();
        old.Files.AddRange(changed);
        old.Fingerprints.AddRange(PrintsOf(current, changed));

        var stuck = replaced.FailedRecorded.ToHashSet(StringComparer.OrdinalIgnoreCase);
        old.Files.AddRange(stuck.Where(p => !old.Files.Contains(p, StringComparer.OrdinalIgnoreCase)).ToList());
        old.Fingerprints.RemoveAll(p => stuck.Contains(p.Path));
        old.Fingerprints.AddRange(PrintsOf(current, stuck));

        //
        // What the newer version replaced: its entry wins over the older record's for the same path,
        // and a file of another mod only the newer version replaced goes back now.
        //
        var oldPaths = old.Files.Concat(old.Overwrote.Select(o => o.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var merged = new List<OverwrittenFile>();
        foreach (var original in current.Overwrote)
        {
            if (!original.SameMod && !oldPaths.Contains(original.Path) && PutOriginalBack(installPath, original))
                continue;
            merged.Add(original);
        }
        merged.AddRange(old.Overwrote.Where(o => !current.Overwrote.Any(c => string.Equals(c.Path, o.Path, StringComparison.OrdinalIgnoreCase))));
        old.Overwrote.Clear();
        old.Overwrote.AddRange(merged);

        var wasPartly = old.Incomplete;
        old.Incomplete = true;
        manifestService.Change(manifest =>
        {
            manifest.Mods.RemoveAll(m => m.ModId == old.ModId && m.IsAddon == old.IsAddon);
            manifest.Mods.Add(old);
        });

        return FinishGoingBack(installPath, folder, log, old, wasPartly, tuned, stuck, elsewhere) with { ChangedLeft = replaced.KeptChanged };
    }

    // The older version is on record as partly installed: its files come back, and once they all are, it reads as whole.
    private UndoResult FinishGoingBack(
        string installPath, string folder, RemovalLog log, InstalledModRecord old, bool wasPartly,
        HashSet<string> tuned, HashSet<string> stuck, List<HeldFile> elsewhere)
    {
        _uninstalled.Forget(old.ModId, old.IsAddon);

        var blocked = new List<string>();
        var back = PutBackMoved(installPath, folder, log, blocked);
        blocked.RemoveAll(tuned.Contains);

        var notSwapped = stuck.ToList();
        foreach (var (path, copy, expected) in elsewhere.Where(f => !stuck.Contains(f.Path) && !tuned.Contains(f.Path)))
        {
            if (copy is not null && CopyHeldBack(installPath, path, copy)) back++;
            else if (copy is not null || (expected && !IsThere(installPath, path))) notSwapped.Add(path);
        }

        var whole = !wasPartly && blocked.Count == 0 && notSwapped.Count == 0;
        if (whole)
        {
            manifestService.Change(manifest =>
            {
                if (manifest.Find(old.ModId, old.IsAddon) is { } now) now.Incomplete = false;
            });
        }

        log.GoingBack = null;
        log.InProgress = false;
        log.Undone = true;
        WriteLog(folder, log);

        AppLog.Info("Undo", $"{old.Name}: back to {old.Version}, {back} item(s){(blocked.Count > 0 ? $"; {blocked.Count} path(s) were occupied and left in {folder}" : "")}");

        if (notSwapped.Count > 0)
            AppLog.Warn("Undo", $"{old.Name}: {notSwapped.Count} file(s) aren't {old.Version}'s, so it is partly installed: {string.Join(", ", notSwapped)}");

        if (blocked.Count == 0) RemovedMods.DeleteHeld(installPath, folder);
        if (whole) _removed.LetReplacedGo(installPath, old.ModId, old.IsAddon);

        return new UndoResult(true, back, blocked) { NotSwapped = notSwapped };
    }

    // Noted before anything moves, so a Go back the app is stopped in the middle of is carried on (CarryOnGoingBack).
    internal void StartGoingBack(string folder, RemovalLog log, InstalledModRecord current)
    {
        log.GoingBack = new GoingBack(current.InstalledAt, current.Incomplete);
        log.InProgress = true;
        WriteLog(folder, log);

        manifestService.Change(manifest =>
        {
            if (manifest.Find(current.ModId, current.IsAddon) is { } now) now.Incomplete = true;
        });
    }

    //
    // A Go back this app was stopped in the middle of. The newer version still on record: it starts over
    // with what is left of it. The older one on record: only its own files are still to come back. A mod
    // installed or removed since by an app that doesn't know this note is left as it is. True when the
    // mod is still only partly installed.
    //
    private bool CarryOnGoingBack(string installPath, string folder, RemovalLog log)
    {
        if (log is { Record: { } old, GoingBack: { } leaving } && manifestService.Load().Find(old.ModId, old.IsAddon) is { } now)
        {
            AppLog.Warn("Undo", $"{old.Name}: going back to {old.Version} was stopped part way; carrying on");

            if (now.InstalledAt == leaving.InstalledAt)
            {
                now.Incomplete = leaving.Incomplete;
                GoBackTo(installPath, now, folder, log, old);
                return manifestService.Load().Find(old.ModId, old.IsAddon) is { Incomplete: true };
            }

            if (now.InstalledAt == old.InstalledAt)
            {
                FinishFrom(installPath, folder, log, old, now);
                return manifestService.Load().Find(old.ModId, old.IsAddon) is { Incomplete: true };
            }
        }

        log.GoingBack = null;
        log.InProgress = false;
        WriteLog(folder, log);
        return false;
    }

    private void FinishFrom(string installPath, string folder, RemovalLog log, InstalledModRecord old, InstalledModRecord now)
    {
        string Full(string path) => Path.Combine(installPath, path.Replace('/', Path.DirectorySeparatorChar));
        bool IsHeld(string path) => File.Exists(Path.Combine(folder, RemovedMods.FilesFolder, path.Replace('/', Path.DirectorySeparatorChar)));

        // On record with the newer version's fingerprint, and still that file: it couldn't be moved out.
        var stuck = now.Files
            .Where(p => now.FingerprintFor(p) is { } print && !(old.FingerprintFor(p) is { } older && SameFile(older, print)) && print.Matches(Full(p)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        log.Entries.RemoveAll(e => e.Outcome == RemovalOutcome.Moved && !IsHeld(e.Path) && IsThere(installPath, e.Path));

        var options = _options.Effective();
        var tuned = log.Entries
            .Where(e => e.Outcome == RemovalOutcome.Moved && IsConfig(e.Path, options) && IsThere(installPath, e.Path) && !stuck.Contains(e.Path))
            .Select(e => e.Path)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var elsewhere = HeldElsewhere(installPath, old, StayedWhenItWent(old, log).Where(e => !IsThere(installPath, e.Path)));

        FinishGoingBack(installPath, folder, log, old, old.Incomplete, tuned, stuck, elsewhere);
    }

    // A file of the older version that isn't in its own holding folder, the copy of it another one has, and whether it should be there.
    private readonly record struct HeldFile(string Path, string? Copy, bool Expected);

    // With no outcome: its removal was cut off before it got to them.
    private static List<(string Path, RemovalOutcome? Outcome)> StayedWhenItWent(InstalledModRecord old, RemovalLog log)
    {
        var files = old.Files.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var outcomes = log.Entries
            .Where(e => files.Contains(e.Path))
            .GroupBy(e => e.Path, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(e => e.Key, e => e.First().Outcome, StringComparer.OrdinalIgnoreCase);

        return
        [
            .. old.Files
                .Select(f => (Path: f, Outcome: outcomes.TryGetValue(f, out var outcome) ? outcome : (RemovalOutcome?)null))
                .Where(f => f.Outcome is null or RemovalOutcome.Failed or RemovalOutcome.KeptForTheUser or RemovalOutcome.AlreadyGone),
        ];
    }

    private static List<HeldFile> HeldElsewhere(
        string installPath, InstalledModRecord old, IEnumerable<(string Path, RemovalOutcome? Outcome)> stayed)
    {
        var files = stayed.ToList();
        if (files.Count == 0) return [];

        var versions = HeldVersions(installPath, old);
        return
        [
            .. files.Select(f => new HeldFile(
                f.Path,
                HeldCopyOf(versions, old, f.Path, sameInstallOnly: f.Outcome == RemovalOutcome.AlreadyGone),
                f.Outcome is null or RemovalOutcome.Failed || (f.Outcome == RemovalOutcome.KeptForTheUser && IsThere(installPath, f.Path)))),
        ];
    }

    private static bool IsConfig(string path, IReadOnlyDictionary<string, ModConfigOptions> options) =>
        ModConfigFiles.IsBepInExConfig(path) || ModConfigFiles.IsServerModConfig(path, ModConfigFiles.OptionsFor(path, options));

    private static bool SameFile(FileFingerprint a, FileFingerprint b) => a.Size == b.Size && a.Sha256 == b.Sha256;

    private static void WriteLog(string folder, RemovalLog log) =>
        SafeFile.WriteText(Path.Combine(folder, RemovedMods.LogName), System.Text.Json.JsonSerializer.Serialize(log));

    private static bool IsThere(string installPath, string path) =>
        File.Exists(Path.Combine(installPath, path.Replace('/', Path.DirectorySeparatorChar)));

    private static bool IsOriginal(string installPath, OverwrittenFile original) =>
        IsThere(installPath, original.Path)
        && new FileFingerprint(original.Path, original.Size, original.Sha256).Matches(Path.Combine(installPath, original.Path.Replace('/', Path.DirectorySeparatorChar)));

    // Every version of this mod an update or a Go back put aside, newest first.
    private static List<(string Folder, InstalledModRecord Record)> HeldVersions(string installPath, InstalledModRecord record) =>
    [
        .. RemovedMods.List(installPath)
            .Where(h => h.Log is { Kind: RemovalKind.ReplacedByUpdate, InProgress: false, Record: { } held }
                && held.ModId == record.ModId && held.IsAddon == record.IsAddon
                && InstallStamp.Matches(h.Log.InstallPath, installPath))
            .Select(h => (h.Folder, h.Log.Record!)),
    ];

    // A held copy of the file: one the same install of the mod left there, edited since or not, or one that is exactly the recorded file.
    private static string? HeldCopyOf(
        List<(string Folder, InstalledModRecord Record)> versions, InstalledModRecord record, string path, bool sameInstallOnly)
    {
        var print = record.FingerprintFor(path);
        var relative = Path.Combine(RemovedMods.FilesFolder, path.Replace('/', Path.DirectorySeparatorChar));
        var copies = versions.Select(v => (v.Record, File: Path.Combine(v.Folder, relative))).Where(c => File.Exists(c.File)).ToList();

        var own = copies.Find(c => c.Record.InstalledAt == record.InstalledAt
            && (c.Record.FingerprintFor(path) is { } theirs ? print is not null && SameFile(print, theirs) : print is null));
        if (own.File is not null || sameInstallOnly || print is null) return own.File;

        return copies
            .Select(c => c.File)
            .FirstOrDefault(f => FileFingerprint.Compute(f, path)?.Sha256.Equals(print.Sha256, StringComparison.OrdinalIgnoreCase) == true);
    }

    private static bool CopyHeldBack(string installPath, string path, string copy)
    {
        if (InstallPathGuard.CheckPlacedPath(installPath, path, out var target) is not null || File.Exists(target) || Directory.Exists(target))
            return false;

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(copy, target, overwrite: false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("Undo", $"couldn't put back {path}: {ex.Message}");
            return false;
        }
    }

    // A file one version replaced, copied back from Data when its path is free and passes the guard.
    // The kept copy stays where it is: going forward again needs it.
    private static bool PutOriginalBack(string installPath, OverwrittenFile original)
    {
        if (IsOriginal(installPath, original)) return true;

        var backup = Path.Combine(AppPaths.DataDirectory, original.BackupPath.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(backup)
            || InstallPathGuard.CheckRecordedPath(installPath, original.Path, out var target) is not null
            || File.Exists(target) || Directory.Exists(target))
        {
            return false;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(backup, target, overwrite: false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("Undo", $"couldn't put back the original {original.Path}: {ex.Message}");
            return false;
        }
    }
}
