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

        var log = RemovedMods.ReadLog(folder);
        if (log is not { Kind: RemovalKind.ReplacedByUpdate, Undone: false, Record: { } old }
            || old.ModId != current.ModId || old.IsAddon != current.IsAddon
            || !InstallStamp.Matches(log.InstallPath, installPath))
        {
            return new UndoResult(false, 0, []);
        }

        profileBackups?.BackupIfChanged(installPath, ProfileBackups.BeforeInstall, current.Name);

        //
        // Settings changed since the update stay as they are; everything else about to come back is
        // "incoming", as an update's new files are: the current copies move out even if changed, and
        // stay recoverable.
        //
        var options = _options.Effective();
        var moved = log.Entries.Where(e => e.Outcome == RemovalOutcome.Moved).Select(e => e.Path).ToList();

        // Files of the older version that stayed when it went: still where they belong while the current
        // version has the same ones, and otherwise held by a later removal, in a folder of its own.
        var stayed = log.Entries
            .Where(e => e.Outcome is RemovalOutcome.Failed or RemovalOutcome.KeptForTheUser && old.Files.Contains(e.Path, StringComparer.OrdinalIgnoreCase))
            .ToList();
        var neverLeft = stayed
            .Select(e => e.Path)
            .Where(p => old.FingerprintFor(p) is { } print && current.FingerprintFor(p) is { } now && print.Size == now.Size && print.Sha256 == now.Sha256)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var elsewhere = stayed
            .Where(e => !neverLeft.Contains(e.Path))
            .Select(e => (e.Path, Copy: HeldCopyOf(installPath, old, e.Path), Expected: e.Outcome == RemovalOutcome.Failed || IsThere(installPath, e.Path)))
            .ToList();

        var returning = moved.Concat(elsewhere.Where(f => f.Copy is not null).Select(f => f.Path)).ToList();
        var tuned = returning
            .Where(p => ModConfigFiles.IsBepInExConfig(p) || ModConfigFiles.IsServerModConfig(p, ModConfigFiles.OptionsFor(p, options)))
            .Where(p =>
            {
                var full = Path.Combine(installPath, p.Replace('/', Path.DirectorySeparatorChar));
                return File.Exists(full) && current.FingerprintFor(p) is { } print && !print.Matches(full);
            })
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var incoming = returning.Where(p => !tuned.Contains(p)).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var replaced = RemoveRecordedFiles(installPath, current, ConfigAction.Preserve,
            tuned.Concat(neverLeft).ToHashSet(StringComparer.OrdinalIgnoreCase), incoming, RemovalKind.ReplacedByUpdate, CancellationToken.None);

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

        log.Undone = true;
        SafeFile.WriteText(Path.Combine(folder, RemovedMods.LogName), System.Text.Json.JsonSerializer.Serialize(log));

        AppLog.Info("Undo", $"{old.Name}: back to {old.Version} from {current.Version}, {back} item(s){(blocked.Count > 0 ? $"; {blocked.Count} path(s) were occupied and left in {folder}" : "")}");

        if (notSwapped.Count > 0)
            AppLog.Warn("Undo", $"{old.Name}: {notSwapped.Count} file(s) aren't {old.Version}'s, so it is partly installed: {string.Join(", ", notSwapped)}");

        if (blocked.Count == 0) RemovedMods.DeleteHeld(installPath, folder);
        if (whole) _removed.LetReplacedGo(installPath, old.ModId, old.IsAddon);

        return new UndoResult(true, back, blocked) { ChangedLeft = replaced.KeptChanged, NotSwapped = notSwapped };
    }

    private static bool IsThere(string installPath, string path) =>
        File.Exists(Path.Combine(installPath, path.Replace('/', Path.DirectorySeparatorChar)));

    private static string? HeldCopyOf(string installPath, InstalledModRecord record, string path)
    {
        if (record.FingerprintFor(path) is not { } print) return null;

        var relative = Path.Combine(RemovedMods.FilesFolder, path.Replace('/', Path.DirectorySeparatorChar));
        return RemovedMods.List(installPath)
            .Where(h => h.Log is { Kind: RemovalKind.ReplacedByUpdate, InProgress: false, Record: { } held }
                && held.ModId == record.ModId && held.IsAddon == record.IsAddon
                && InstallStamp.Matches(h.Log.InstallPath, installPath))
            .Select(h => Path.Combine(h.Folder, relative))
            .FirstOrDefault(f => File.Exists(f) && FileFingerprint.Compute(f, path)?.Sha256.Equals(print.Sha256, StringComparison.OrdinalIgnoreCase) == true);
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
