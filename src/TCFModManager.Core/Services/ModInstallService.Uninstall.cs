using TCFModManager.Core.Models;

namespace TCFModManager.Core.Services;

public sealed partial class ModInstallService
{
    //
    // Removes a mod this app installed (D23): every recorded file that is still exactly what was placed
    // and that no other mod owns is MOVED into the install's holding folder, never deleted; the files it
    // replaced are put back (D22, R16); every path's outcome is logged and written to removal.json
    // (D26). <paramref name="configs"/> decides what happens to the mod's own config JSON files first.
    //
    public Task<UninstallResult> UninstallAsync(
        string installPath,
        InstalledModRecord record,
        ConfigAction configs = ConfigAction.Keep,
        CancellationToken ct = default,
        RemovalBatch? batch = null) =>
        ForegroundTask.Run(() => InstallGate.Run(InstallWork.Remove, record.Name, () =>
        {
            EnsureRecordBelongsHere(record, installPath);
            if (manifestService.Load().Find(record.ModId, record.IsAddon) is { } fresh) record = fresh;

            EnsureInstallNotInUse(ModInstallAction.Remove, installPath);
            EnsureRecordBelongsHere(record, installPath);
            EnsureNotOnDiskTwice(record, installPath);
            RecoverInterruptedInstalls(installPath);
            if (manifestService.Load().Find(record.ModId, record.IsAddon) is { } settled) record = settled;

            // The SPT profiles as they were before the removal (OPEN-12 F4).
            profileBackups?.BackupIfChanged(installPath, ProfileBackups.BeforeRemove, record.Name);

            var result = RemoveRecordedFiles(installPath, record, configs, null, null, RemovalKind.AppInstalled, ct, batch);

            // A mod that is gone has no shipped copies worth keeping. An update does not come through
            // here, which is why this is safe to do unconditionally - see InstallAsync.
            if (result.FailedRecorded.Count == 0) _configs.Baselines.Remove(record.ModId, record.IsAddon);

            return result;
        }), ct);

    //
    // Installs this app was stopped in the middle of, settled so every file they placed is owned by a
    // record (OPEN-12 F1, see InstallJournal), and removals and Go backs it was stopped in
    // (SettleRemovals). Run before every change to the install, and by the App once at start. Returns
    // the names of the mods now marked partly installed.
    //
    public IReadOnlyList<string> RecoverInterruptedInstalls(string installPath)
    {
        if (string.IsNullOrWhiteSpace(installPath) || !Directory.Exists(installPath)) return [];

        try
        {
            return InstallGate.Run(InstallWork.Install, null, () =>
            {
                List<string> partly = [.. _journal.Recover(installPath, manifestService), .. SettleRemovals(installPath)];
                return partly;
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("Install", $"couldn't settle interrupted installs and removals: {ex.Message}");
            return [];
        }
    }

    //
    // A record stamped with a different install is never acted on here (D17). An unstamped one - made
    // before v1.19.0 - is: the App names the install in its confirmation before anything happens.
    //
    private static void EnsureRecordBelongsHere(InstalledModRecord record, string installPath)
    {
        if (record.InstallPath is not { } stamped) return;
        if (InstallStamp.Matches(stamped, installPath)) return;

        // The install it names is gone - moved or renamed to this one (AdoptMovedInstall, which the
        // App runs at start, re-stamps it on disk; this lets it through before the next start).
        if (!Directory.Exists(stamped) && InstallStamp.AppIsInside(installPath)) return;

        AppLog.Warn("Remove", $"{record.Name}: its record belongs to {stamped}, not {installPath}; refused");
        throw new ModInstallException(ModInstallFailure.RecordFromAnotherInstall)
        {
            ModName = record.Name,
            Folder = stamped,
        };
    }

    //
    // Refuses a record with a file that is both live and disabled (OPEN-49 Q2). Checked per file: a
    // mod sharing its folder (OPEN-28) can have its own files disabled while the folder stays live.
    //
    private static void EnsureNotOnDiskTwice(
        InstalledModRecord record, string installPath, ModInstallAction action = ModInstallAction.Remove)
    {
        foreach (var file in record.Files)
        {
            if (!DisabledModPaths.IsOnDiskTwice(installPath, file)) continue;

            var folder = InstallPathGuard.ModFolderOf(file) ?? file;
            AppLog.Warn(action == ModInstallAction.Remove ? "Remove" : "Install", $"{record.Name}: {folder} is both live and disabled; refused");
            throw new ModInstallException(ModInstallFailure.RemovalDuplicate)
            {
                ModName = record.Name,
                Folder = folder,
                Action = action,
            };
        }
    }

    //
    // The removal itself, shared by Remove and the update path. For every recorded file, in order:
    // kept for the user (keep/preserve), refused by InstallPathGuard (D13), kept because another record
    // owns it (D9), already gone, kept because it changed since install (D21 - unless an update is about
    // to place over it, when it is moved and so stays recoverable), otherwise moved into holding (D23).
    //
    // <paramref name="keep"/>: configs ConfigCarryOver could not copy aside. <paramref name="incoming"/>:
    // what the update will place. Both null on a real removal.
    //
    private UninstallResult RemoveRecordedFiles(
        string installPath,
        InstalledModRecord record,
        ConfigAction configs,
        IReadOnlySet<string>? keep,
        IReadOnlySet<string>? incoming,
        RemovalKind kind,
        CancellationToken ct,
        RemovalBatch? batch = null,
        bool keepRecord = false)
    {
        var failed = new List<string>();
        var failedRecorded = new List<string>();
        var movedChanged = new List<string>();
        var refused = new List<string>();
        var keptChanged = new List<string>();
        var keptOwned = new List<string>();
        var moved = 0;
        var restored = 0;

        var options = _options.Effective();

        //
        // A real removal acts on each recorded file where it sits now - live, or in its ".disabled"
        // counterpart (OPEN-49) - resolved once before anything moves. Record keys stay in the enabled
        // form; trail entries and held copies use the path on disk.
        //
        var resolved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (kind == RemovalKind.AppInstalled)
        {
            foreach (var file in record.Files) resolved.TryAdd(file, DisabledModPaths.WhereNow(installPath, file));
        }

        Func<string, string> onDiskOf = kind == RemovalKind.AppInstalled
            ? relative => resolved.TryGetValue(relative, out var found) ? found : DisabledModPaths.WhereNow(installPath, relative)
            : relative => relative;

        var disabledFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        //
        // A real removal rescues both a mod's settings and the documents the user wrote in it, and the
        // user-data half is read off disk rather than from the record: SVM's presets are written by its
        // own generator and appear in no file list, which is exactly the case worth rescuing.
        //
        // Read once: the install gate holds the manifest still for the whole removal.
        var records = manifestService.Load().Mods;

        var kept = new KeptConfigs(0, null);

        List<string> configFiles = configs == ConfigAction.Keep
            ?
            [
                .. ModConfigFiles.InRecord(record, options).Select(onDiskOf),
                .. ModConfigFiles.UserDataOnDisk(installPath, record, options, records),
            ]
            : [];

        var startedAt = DateTimeOffset.UtcNow;
        var session = RemovedMods.Begin(installPath, record.Name, kind, record, batch,
            configsFolder: configFiles.Count > 0 ? ModConfigFiles.ArchiveFolder(AppPaths.LegacyConfigsDirectory, record.Name, startedAt) : null);

        if (configFiles.Count > 0)
            kept = ModConfigFiles.MoveOut(installPath, configFiles, record.Name, startedAt);
        session.Log.ConfigsKeptFolder = kept.Folder;

        // An update: the settings are already copied aside and about to be replaced, but the user's own
        // documents stay where they are.
        HashSet<string> preserve = configs == ConfigAction.Preserve
            ? ModConfigFiles.UserDataInRecord(record, options).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Every file another record lists - those stay with their other owner (D9).
        var owned = records
            .Where(m => !(m.ModId == record.ModId && m.IsAddon == record.IsAddon))
            .SelectMany(m => m.Files)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var relative in record.Files)
        {
            ct.ThrowIfCancellationRequested();

            if ((keep is not null && keep.Contains(relative)) || preserve.Contains(relative))
            {
                session.Note(relative, RemovalOutcome.KeptForTheUser);
                continue;
            }

            var onDisk = onDiskOf(relative);
            if (!string.Equals(onDisk, relative, StringComparison.OrdinalIgnoreCase)
                && InstallPathGuard.ModFolderOf(relative) is { } recordFolder)
            {
                disabledFolders.Add(recordFolder);
            }

            // A file in a new-file-only area (R17) is taken only when its fingerprint proves it is the
            // copy this app placed; anything else there stays, as SPT's or the game's.
            if (InstallPathGuard.CheckRecordedPath(installPath, onDisk, out var fullPath) is { } refusal
                && !(refusal == PathRefusal.Protected && InstallPathGuard.ProvenPlacedFile(installPath, record, relative, out fullPath)))
            {
                refused.Add(onDisk);
                session.Note(onDisk, RemovalOutcome.Refused, refusal);
                continue;
            }

            if (owned.Contains(relative))
            {
                keptOwned.Add(onDisk);
                session.Note(onDisk, RemovalOutcome.KeptOwnedByAnotherMod);
                continue;
            }

            if (!File.Exists(fullPath))
            {
                session.Note(onDisk, RemovalOutcome.AlreadyGone);
                continue;
            }

            var changedDll = false;
            if (record.FingerprintFor(relative) is { } print
                && !print.Matches(fullPath)
                && !(kind == RemovalKind.ReplacedByUpdate && incoming is not null && incoming.Contains(relative)))
            {
                changedDll = kind == RemovalKind.ReplacedByUpdate && relative.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
                if (!changedDll)
                {
                    keptChanged.Add(onDisk);
                    session.Note(onDisk, RemovalOutcome.KeptChangedSinceInstall);
                    continue;
                }
            }

            try
            {
                session.MoveFileIn(fullPath, onDisk);
                session.Note(onDisk, RemovalOutcome.Moved);
                moved++;
                if (changedDll)
                {
                    movedChanged.Add(onDisk);
                    AppLog.Info("Remove", $"{record.Name}: {onDisk} changed since install and the update doesn't ship it; held with the old version");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("Remove", $"{record.Name}: couldn't move {onDisk} out: {ex.Message}");
                failed.Add(onDisk);
                failedRecorded.Add(relative);
                session.Note(onDisk, RemovalOutcome.Failed);
            }
        }

        session.TrySave();

        // On a real removal, what this mod replaced comes back - on the side its mod folder sat on.
        // An update carries them forward instead.
        if (kind == RemovalKind.AppInstalled)
            restored = RestoreOriginals(installPath, record, FreedOriginals(record, failedRecorded), session, path => SideOf(path, disabledFolders));

        var foldersLeft = TidyAfterRemoval(installPath, record, session, records, onDiskOf);

        var leftBehind = kind == RemovalKind.AppInstalled && failedRecorded.Count > 0 ? LeftBehind(record, failedRecorded) : null;
        if (!keepRecord)
        {
            manifestService.Change(manifest =>
            {
                manifest.Mods.RemoveAll(m => m.ModId == record.ModId && m.IsAddon == record.IsAddon);
                if (leftBehind is not null) manifest.Mods.Add(leftBehind);
            });
        }

        if (leftBehind is not null)
            AppLog.Warn("Remove", $"{record.Name}: {failedRecorded.Count} file(s) couldn't be moved; kept a partly-installed record for them");
        else if (kind != RemovalKind.ReplacedByUpdate)
            _uninstalled.Add(record.ModId, record.IsAddon);

        var holding = _removed.Finish(session);

        return new UninstallResult(moved, failed, kept.Count, kept.Folder, refused)
        {
            KeptChanged = keptChanged,
            KeptOwned = keptOwned,
            OriginalsRestored = restored,
            HoldingFolder = holding,
            FoldersLeft = foldersLeft,
            FailedRecorded = failedRecorded,
            MovedChanged = movedChanged,
        };
    }

    //
    // The folders a removal emptied: the mod's own ones it took files from, the empty ones the archive
    // shipped - while still empty and no other record lists them; an update's own install creates them
    // again - the ones the install created, and an emptied ".disabled" container. Returns, on a real
    // removal, the mod's folders that had to stay because they hold files it didn't install - said in
    // the result and marked on the leftover's card, never taken.
    //
    private static List<FolderLeft> TidyAfterRemoval(
        string installPath, InstalledModRecord record, RemovalSession session, IReadOnlyList<InstalledModRecord> records, Func<string, string> onDiskOf)
    {
        var others = records.Where(m => !(m.ModId == record.ModId && m.IsAddon == record.IsAddon)).ToList();
        var touched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var taken = session.Log.Entries.Where(e => e.Outcome is RemovalOutcome.Moved or RemovalOutcome.AlreadyGone);

        foreach (var entry in taken)
            NoteFoldersToTidy(installPath, Path.GetFullPath(Path.Combine(installPath, entry.Path.Replace('/', Path.DirectorySeparatorChar))), touched);

        var otherEmptyFolders = others.SelectMany(m => m.EmptyFolders).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in record.EmptyFolders.Where(f => !otherEmptyFolders.Contains(f)))
        {
            if (InstallPathGuard.CheckRecordedPath(installPath, onDiskOf(folder), out var fullFolder) is null)
                NoteFoldersToTidy(installPath, Path.Combine(fullFolder, "_"), touched);
        }

        TidyEmptyFolders(installPath, touched);

        var otherCreatedFolders = others.SelectMany(m => m.CreatedFolders).ToHashSet(StringComparer.OrdinalIgnoreCase);
        TidyCreatedFolders(installPath, record.CreatedFolders.Where(f => !otherCreatedFolders.Contains(f)));

        var disabledContainers = session.Log.Entries
            .Select(e => DisabledModPaths.TryFindRelativeContainer(e.Path, out var container, out var disabled) && disabled ? container : null)
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var container in disabledContainers)
            ModDisableService.TryRemoveEmptyDisabledContainer(Path.Combine(installPath, container.Replace('/', Path.DirectorySeparatorChar)));

        List<FolderLeft> left = session.Log.Kind == RemovalKind.ReplacedByUpdate ? [] : FoldersLeftBehind(installPath, record, onDiskOf);
        session.Log.FoldersLeft = [.. left.Select(f => f.Folder)];
        return left;
    }

    private static List<OverwrittenFile> FreedOriginals(InstalledModRecord record, List<string> stuck) =>
        [.. record.Overwrote.Where(o => !stuck.Contains(o.Path, StringComparer.OrdinalIgnoreCase))];

    // stillOwes: the files that went are only part of it, so what the mod replaced is still to go back.
    private static InstalledModRecord LeftBehind(InstalledModRecord record, List<string> files, bool stillOwes = false)
    {
        var keep = files.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var node = System.Text.Json.JsonSerializer.SerializeToNode(record)!.AsObject();

        node[nameof(InstalledModRecord.Files)] = System.Text.Json.JsonSerializer.SerializeToNode(files);
        node[nameof(InstalledModRecord.Folders)] = System.Text.Json.JsonSerializer.SerializeToNode(InstalledModFolders.FromPlacedFiles(files));
        node[nameof(InstalledModRecord.Fingerprints)] =
            System.Text.Json.JsonSerializer.SerializeToNode(record.Fingerprints.Where(p => keep.Contains(p.Path)).ToList());
        if (!stillOwes)
        {
            node[nameof(InstalledModRecord.Overwrote)] =
                System.Text.Json.JsonSerializer.SerializeToNode(record.Overwrote.Where(o => keep.Contains(o.Path)).ToList());
            node[nameof(InstalledModRecord.EmptyFolders)] = new System.Text.Json.Nodes.JsonArray();
        }
        node[nameof(InstalledModRecord.Incomplete)] = true;

        return System.Text.Json.JsonSerializer.Deserialize<InstalledModRecord>(node)!;
    }

    //
    // Puts back what this mod replaced (D22): every original except an earlier copy of the same mod
    // proven by its GUID (R16), and only where the path is free and passes the path checks. Every kept
    // copy then moves out of Data into the holding folder, so Undo has it and retention clears it.
    //
    private static int RestoreOriginals(
        string installPath, InstalledModRecord record, IReadOnlyList<OverwrittenFile> originals, RemovalSession session, Func<string, string> placeOf)
    {
        var restored = 0;

        foreach (var original in originals)
        {
            var backup = Path.Combine(AppPaths.DataDirectory, original.BackupPath.Replace('/', Path.DirectorySeparatorChar));
            var place = placeOf(original.Path);

            if (!File.Exists(backup))
            {
                session.Note(place, RemovalOutcome.OriginalMissing);
                continue;
            }

            try
            {
                if (original.SameMod)
                {
                    session.Note(place, RemovalOutcome.OriginalHeldSameMod);
                }
                else if (InstallPathGuard.CheckRecordedPath(installPath, place, out var target) is { } refusal)
                {
                    session.Note(place, RemovalOutcome.Refused, refusal);
                }
                else if (File.Exists(target))
                {
                    session.Note(place, RemovalOutcome.OriginalNotRestoredOccupied);
                }
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Copy(backup, target, overwrite: false);

                    if (!new FileFingerprint(original.Path, original.Size, original.Sha256).Matches(target))
                        AppLog.Warn("Remove", $"{record.Name}: put back {original.Path}, but its kept copy no longer matches what was kept");

                    session.Note(place, RemovalOutcome.OriginalRestored);
                    restored++;
                }

                session.MoveOriginalIn(original.BackupPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("Remove", $"{record.Name}: couldn't put back {place}: {ex.Message}");
                session.Note(place, RemovalOutcome.Failed);
            }
        }

        TidyEmptyOriginalsFolders(record);
        return restored;
    }

    // A recorded path moved to its ".disabled" counterpart when its mod folder was found disabled.
    private static string SideOf(string recordPath, HashSet<string> disabledFolders) =>
        InstallPathGuard.ModFolderOf(recordPath) is { } folder
        && disabledFolders.Contains(folder)
        && DisabledModPaths.TryGetRelativeCounterpart(recordPath, out var counterpart)
            ? counterpart
            : recordPath;

    // Removes the now-empty Data\overwritten\<mod>\<time>\... folders - only empty ones, only in there.
    private static void TidyEmptyOriginalsFolders(InstalledModRecord record)
    {
        var key = record.IsAddon ? $"{record.ModId}-addon" : record.ModId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var root = Path.Combine(AppPaths.DataDirectory, OverwrittenDirectoryName, key);
        if (!Directory.Exists(root)) return;

        try
        {
            foreach (var dir in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length).Append(root))
            {
                if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void TidyCreatedFolders(string installPath, IEnumerable<string> folders)
    {
        foreach (var folder in folders.OrderByDescending(f => f.Count(c => c == '/')))
        {
            if (!InstallPathGuard.MayRemoveCreatedFolder(installPath, DisabledModPaths.WhereNow(installPath, folder), out var full))
                continue;

            try
            {
                if (Directory.Exists(full) && !Directory.EnumerateFileSystemEntries(full).Any()) Directory.Delete(full);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    //
    // What removing this record, and the records going with it, would leave in each of its mod folders:
    // the files no record lists. A folder another record still has files in, or that a hand removal
    // would refuse, is not included.
    //
    public List<LeftoverFolder> LeftoversOf(string installPath, InstalledModRecord record, IEnumerable<InstalledModRecord> alsoGoing)
    {
        var going = alsoGoing.Append(record).ToList();
        var goingKeys = going.Select(r => (r.ModId, r.IsAddon)).ToHashSet();
        var goingFiles = going.SelectMany(r => r.Files).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var otherFiles = manifestService.Snapshot().Mods
            .Where(m => !goingKeys.Contains((m.ModId, m.IsAddon)))
            .SelectMany(m => m.Files)
            .ToList();
        var walk = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var leftovers = new List<LeftoverFolder>();

        foreach (var recordFolder in record.Files.Select(InstallPathGuard.ModFolderOf).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var folder = DisabledModPaths.WhereNow(installPath, recordFolder);
            var full = Path.GetFullPath(Path.Combine(installPath, folder.Replace('/', Path.DirectorySeparatorChar)));
            if (!Directory.Exists(full) || InstallPathGuard.CheckModFolder(installPath, full) is not null) continue;
            if (otherFiles.Any(f => f.StartsWith(recordFolder + "/", StringComparison.OrdinalIgnoreCase))) continue;

            try
            {
                var files = Directory.EnumerateFiles(full, "*", walk)
                    .Select(f => Path.GetRelativePath(full, f).Replace('\\', '/'))
                    .Where(f => !goingFiles.Contains(recordFolder + "/" + f))
                    .Order(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                if (files.Count > 0) leftovers.Add(new LeftoverFolder(folder, full, files));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("Remove", $"{record.Name}: couldn't read {folder}: {ex.Message}");
            }
        }

        return leftovers;
    }

    private static void TidyEmptyFolders(string installPath, HashSet<string> touchedDirectories)
    {
        foreach (var dir in touchedDirectories.OrderByDescending(d => d.Length))
        {
            try
            {
                if (Directory.Exists(dir)
                    && InstallPathGuard.MayRemoveEmptyFolder(installPath, dir)
                    && !Directory.EnumerateFileSystemEntries(dir).Any())
                {
                    Directory.Delete(dir);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Directory that won't delete is left alone.
            }
        }
    }

    private static void NoteFoldersToTidy(string installPath, string fullPath, HashSet<string> touched)
    {
        // Only a mod's own folder and what's below it are ever tidied away (D14).
        for (var dir = Path.GetDirectoryName(fullPath);
             dir is not null && InstallPathGuard.MayRemoveEmptyFolder(installPath, dir);
             dir = Path.GetDirectoryName(dir))
        {
            touched.Add(dir);
        }
    }

    //
    // Removes a mod installed by hand (D15, D23): every folder (or loose DLL) is checked first, and only
    // when all pass are they moved - whole - into the holding folder. <paramref name="configsFolder"/> is
    // where KeepLegacyConfigs put the mod's configs, if it did, so Undo can bring them back too.
    //
    public string? RemoveHandInstalled(
        IReadOnlyList<string> paths, string installPath, string modName, string? configsFolder = null, RemovalBatch? batch = null) =>
        InstallGate.Run(InstallWork.Remove, modName, () => RemoveHandInstalledInside(paths, installPath, modName, configsFolder, batch));

    private string? RemoveHandInstalledInside(
        IReadOnlyList<string> paths, string installPath, string modName, string? configsFolder, RemovalBatch? batch)
    {
        if (string.IsNullOrWhiteSpace(installPath))
            throw new ModInstallException(ModInstallFailure.NoInstallFolder);

        EnsureInstallNotInUse(ModInstallAction.Remove, installPath);
        RecoverInterruptedInstalls(installPath);

        foreach (var path in paths)
        {
            if (InstallPathGuard.CheckRemovableFolder(installPath, path) is { } refusal)
            {
                AppLog.Warn("Remove", $"refused to remove {path} ({refusal})");
                throw new ModInstallException(ModInstallFailure.RemovalRefused) { Folder = path, Refusal = refusal };
            }
        }

        profileBackups?.BackupIfChanged(installPath, ProfileBackups.BeforeRemove, modName);

        var root = Path.GetFullPath(installPath);
        var session = RemovedMods.Begin(installPath, modName, RemovalKind.HandInstalled, record: null, batch,
            [.. paths.Select(p => Path.GetRelativePath(root, Path.GetFullPath(p)).Replace('\\', '/'))], configsFolder);

        string? held = null;
        try
        {
            foreach (var path in paths)
            {
                var full = Path.GetFullPath(path);
                var relative = Path.GetRelativePath(root, full).Replace('\\', '/');

                try
                {
                    if (Directory.Exists(full)) session.MoveFolderIn(full, relative);
                    else if (File.Exists(full)) session.MoveFileIn(full, relative);
                    else
                    {
                        session.Note(relative, RemovalOutcome.AlreadyGone);
                        continue;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    session.Note(relative, RemovalOutcome.Failed);
                    throw Stopped(modName, path, ex);
                }

                session.Note(relative, RemovalOutcome.Moved);
            }
        }
        finally
        {
            held = _removed.Finish(session);
        }

        return held;
    }

    private static ModInstallException Stopped(string modName, string path, Exception ex)
    {
        AppLog.Warn("Remove", $"{modName}: stopped at {path}: {ex.Message}");
        return new ModInstallException(ModInstallFailure.RemovalStopped, ex) { ModName = modName, Folder = path };
    }

    //
    // Removes one mod installed by hand from a folder it shares with others (OPEN-28 R6): only the
    // files the share owns move to the holding folder, the folder and every other mod's files stay.
    // A whole-folder entry goes through RemoveHandInstalled as before.
    //
    public string? RemoveHandInstalledShare(
        InstalledMod share, string installPath, string modName, string? configsFolder = null, RemovalBatch? batch = null) =>
        InstallGate.Run(InstallWork.Remove, modName, () => RemoveHandInstalledShareInside(share, installPath, modName, configsFolder, batch));

    private string? RemoveHandInstalledShareInside(
        InstalledMod share, string installPath, string modName, string? configsFolder, RemovalBatch? batch)
    {
        if (share.OwnedFiles is not { } owned)
            return RemoveHandInstalledInside([share.FolderPath], installPath, modName, configsFolder, batch);

        if (string.IsNullOrWhiteSpace(installPath))
            throw new ModInstallException(ModInstallFailure.NoInstallFolder);

        EnsureInstallNotInUse(ModInstallAction.Remove, installPath);
        RecoverInterruptedInstalls(installPath);

        if (InstallPathGuard.CheckModFolder(installPath, share.FolderPath) is { } folderRefusal)
        {
            AppLog.Warn("Remove", $"refused to remove {share.FolderPath} ({folderRefusal})");
            throw new ModInstallException(ModInstallFailure.RemovalRefused) { Folder = share.FolderPath, Refusal = folderRefusal };
        }

        var root = Path.GetFullPath(installPath);
        var folder = Path.GetFullPath(share.FolderPath);
        var files = new List<(string Full, string Relative)>();

        foreach (var file in owned)
        {
            var full = Path.GetFullPath(Path.Combine(folder, file.Replace('/', Path.DirectorySeparatorChar)));
            var relative = Path.GetRelativePath(root, full).Replace('\\', '/');

            var refusal = full.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                ? InstallPathGuard.CheckRecordedPath(installPath, relative, out _)
                : PathRefusal.NotAModFolder;

            if (refusal is not null)
            {
                AppLog.Warn("Remove", $"refused to remove {full} ({refusal})");
                throw new ModInstallException(ModInstallFailure.RemovalRefused) { Folder = full, Refusal = refusal };
            }

            files.Add((full, relative));
        }

        profileBackups?.BackupIfChanged(installPath, ProfileBackups.BeforeRemove, modName);

        var session = RemovedMods.Begin(installPath, modName, RemovalKind.HandInstalled, record: null, batch,
            [.. files.Select(f => f.Relative)], configsFolder);
        var touched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string? held = null;
        try
        {
            foreach (var (full, relative) in files)
            {
                if (!File.Exists(full))
                {
                    session.Note(relative, RemovalOutcome.AlreadyGone);
                    continue;
                }

                try
                {
                    session.MoveFileIn(full, relative);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    session.Note(relative, RemovalOutcome.Failed);
                    throw Stopped(modName, full, ex);
                }

                session.Note(relative, RemovalOutcome.Moved);
                NoteFoldersToTidy(installPath, full, touched);
            }
        }
        finally
        {
            TidyEmptyFolders(installPath, touched);
            held = _removed.Finish(session);
        }

        return held;
    }
}
