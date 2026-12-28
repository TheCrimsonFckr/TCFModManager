using TCFModManager.Core.Models;

namespace TCFModManager.Core.Services;

public sealed partial class ModInstallService
{
    //
    // OPEN-103 S14: removals this app was stopped in the middle of, settled from what their holding
    // folders hold. One that had moved everything is finished; one that hadn't keeps a partly installed
    // record of the files still in the install. Either way Undo can put it back. A Go back is carried
    // on to its end, after the removals. Returns the names of the mods now marked partly installed.
    // Left for later while SPT runs from the install.
    //
    private List<string> SettleRemovals(string installPath)
    {
        var partly = new List<string>();
        var interrupted = RemovedMods.Interrupted(installPath);
        if (interrupted.Count == 0 || RunningBlockers(installPath).Count > 0) return partly;

        foreach (var (folder, log) in interrupted.OrderBy(i => i.Log.GoingBack is not null))
        {
            try
            {
                if (log.GoingBack is null ? SettleRemoval(installPath, folder, log) : CarryOnGoingBack(installPath, folder, log)) partly.Add(log.ModName);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("Remove", $"{log.ModName}: couldn't settle its interrupted {(log.GoingBack is null ? "removal" : "Go back")}: {ex.Message}");
            }
        }

        return partly;
    }

    private bool SettleRemoval(string installPath, string folder, RemovalLog log)
    {
        var session = new RemovalSession(installPath, folder, log);
        if (log.ConfigsKeptFolder is { } configs && !Directory.Exists(configs)) log.ConfigsKeptFolder = null;

        var allMoved = log.Entries.Count > 0;
        if (!allMoved)
        {
            foreach (var path in session.HeldPaths()) session.Note(path, RemovalOutcome.Moved);

            if (log.Entries.Count == 0 && log.ConfigsKeptFolder is null)
            {
                AppLog.Info("Remove", $"{log.ModName}: its removal was stopped before anything moved");
                RemovedMods.DeleteHeld(installPath, folder);
                return false;
            }
        }

        AppLog.Warn("Remove", $"{log.ModName}: its removal was stopped part way; {log.Entries.Count(e => e.Outcome == RemovalOutcome.Moved)} item(s) had moved");

        if (log is not { Kind: RemovalKind.AppInstalled, Record: { } record })
        {
            _removed.Finish(session);
            return false;
        }

        var left = allMoved
            ? [.. log.Entries.Where(e => e.Outcome == RemovalOutcome.Failed).Select(e => DisabledModPaths.ToEnabledRelativePath(e.Path))]
            : StillInstalled(installPath, record, session);
        allMoved |= left.Count == 0;

        if (allMoved)
        {
            FinishOriginals(installPath, record, FreedOriginals(record, left), session);
            TidyAfterRemoval(installPath, record, session, manifestService.Load().Mods, path => DisabledModPaths.WhereNow(installPath, path));
        }

        var leftBehind = left.Count == 0 ? null : LeftBehind(record, left, stillOwes: !allMoved);
        manifestService.Change(manifest =>
        {
            var now = manifest.Find(record.ModId, record.IsAddon);
            if (now is null || now.InstalledAt != record.InstalledAt) return;

            manifest.Mods.Remove(now);
            if (leftBehind is not null) manifest.Mods.Add(leftBehind);
        });

        var gone = manifestService.Load().Find(record.ModId, record.IsAddon) is null;
        if (gone) _uninstalled.Add(record.ModId, record.IsAddon);

        _removed.Finish(session);
        return !gone && leftBehind is not null;
    }

    private static List<string> StillInstalled(string installPath, InstalledModRecord record, RemovalSession session)
    {
        var held = session.Log.Entries.Select(e => DisabledModPaths.ToEnabledRelativePath(e.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var left = new List<string>();

        foreach (var file in record.Files.Where(f => !held.Contains(f)))
        {
            var place = DisabledModPaths.WhereNow(installPath, file);
            if (File.Exists(Path.Combine(installPath, place.Replace('/', Path.DirectorySeparatorChar)))) left.Add(file);
            else session.Note(place, RemovalOutcome.AlreadyGone);
        }

        return left;
    }

    // What the mod had replaced: notes what already went back, then puts back the rest.
    private static void FinishOriginals(string installPath, InstalledModRecord record, List<OverwrittenFile> originals, RemovalSession session)
    {
        var disabledFolders = DisabledFoldersOf(session.Log);
        var rest = new List<OverwrittenFile>();

        foreach (var original in originals)
        {
            var place = SideOf(original.Path, disabledFolders);
            var inData = File.Exists(Path.Combine(AppPaths.DataDirectory, original.BackupPath.Replace('/', Path.DirectorySeparatorChar)));
            var wentBack = !original.SameMod
                && InstallPathGuard.CheckRecordedPath(installPath, place, out var target) is null
                && new FileFingerprint(original.Path, original.Size, original.Sha256).Matches(target);

            if (inData && !wentBack)
            {
                rest.Add(original);
                continue;
            }

            if (inData) session.MoveOriginalIn(original.BackupPath);

            session.Note(place, wentBack ? RemovalOutcome.OriginalRestored
                : !inData && !File.Exists(Path.Combine(session.Folder, RemovedMods.OriginalsFolder, original.BackupPath.Replace('/', Path.DirectorySeparatorChar)))
                    ? RemovalOutcome.OriginalMissing
                : original.SameMod ? RemovalOutcome.OriginalHeldSameMod
                : RemovalOutcome.OriginalNotRestoredOccupied);
        }

        RestoreOriginals(installPath, record, rest, session, path => SideOf(path, disabledFolders));
    }

    private static HashSet<string> DisabledFoldersOf(RemovalLog log) =>
        log.Entries
            .Where(e => DisabledModPaths.IsRelativePathDisabled(e.Path))
            .Select(e => InstallPathGuard.ModFolderOf(DisabledModPaths.ToEnabledRelativePath(e.Path)))
            .OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
}
