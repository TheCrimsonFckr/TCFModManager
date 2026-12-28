using TCFModManager.Core.Models;

namespace TCFModManager.Core.Services;

// One mod folder (or loose DLL) moved between a container and its ".disabled" sibling.
public sealed record ModMove(string From, string To);

// The same mod folder present in both a container and its ".disabled" sibling - one copy loaded by
// SPT, one not. Neither cleanly enabled nor cleanly disabled until one of them is set aside.
public sealed record ModDuplicatePair(InstalledMod Enabled, InstalledMod Disabled);

// Why a mod couldn't be moved.
public enum ModMoveProblem
{
    // There is no other place it could go.
    NoDestination,

    // Something is already where it would go. Path is that place.
    DestinationTaken,

    // It isn't where the run being undone left it.
    ChangedSince,

    // Windows refused the move. Detail is the system's own message.
    Refused,
}

// A mod that couldn't be moved, and why. Worded by the app's ModMoveProblems.
public sealed record ModDisableFailure(string ModName, ModMoveProblem Problem, string? Path = null, string? Detail = null)
{
    internal string LogText => (Path ?? Detail) is { } more ? $"{Problem}: {more}" : Problem.ToString();
}

// What a disable/enable run actually did. Moved is the exact set to undo.
public sealed record ModDisableOutcome(IReadOnlyList<ModMove> Moved, IReadOnlyList<ModDisableFailure> Failed)
{
    public static ModDisableOutcome Empty { get; } = new([], []);

    // The mods that are still where they were.
    public IReadOnlyList<InstalledMod> Stuck { get; init; } = [];
}

//
// Disables and re-enables installed mods by moving them between a container SPT loads from and a
// ".disabled" sibling of it - nothing is deleted, and a mod's own files (server configs included)
// travel with it. Client mod settings live in BepInEx\config, outside the mod folder, so they are
// never touched either way.
//
public static class ModDisableService
{
    // Hidden folder inside the SPT install holding copies set aside by ResolveDuplicate. Sits
    // outside every mod container, so nothing here is loaded by SPT or listed by the scanner.
    private const string DuplicatesFolderName = ".tcfmm-duplicates";

    //
    // Moves each mod into the requested state, skipping any already in it. Partial success is
    // normal: everything that could move is moved and reported, everything that couldn't is
    // returned as a failure rather than aborting the rest.
    //
    // <paramref name="installPath"/> scopes the in-use check to the install being changed, so a
    // second SPT running elsewhere on the machine isn't a reason to refuse. Optional only because
    // not every caller has the root in hand; passing it is always better.
    public static ModDisableOutcome Apply(
        IEnumerable<InstalledMod> mods, bool disable, string? installPath = null, bool serverMayRun = false) =>
        InstallGate.Run(disable ? InstallWork.Disable : InstallWork.Enable, null, () => ApplyInside(mods, disable, installPath, serverMayRun));

    private static ModDisableOutcome ApplyInside(
        IEnumerable<InstalledMod> mods, bool disable, string? installPath, bool serverMayRun)
    {
        var targets = mods.Where(mod => mod.IsDisabled != disable).ToList();
        if (targets.Count == 0) return ModDisableOutcome.Empty;

        ModInstallService.EnsureInstallNotInUse(
            disable ? ModInstallAction.Disable : ModInstallAction.Enable, installPath, gameOnly: serverMayRun);

        var moved = new List<ModMove>();
        var failed = new List<ModDisableFailure>();
        var stuck = new List<InstalledMod>();

        foreach (var mod in targets)
        {
            var destination = DisabledModPaths.Counterpart(mod.FolderPath);

            if (destination is null)
            {
                failed.Add(new ModDisableFailure(mod.Name, ModMoveProblem.NoDestination));
                stuck.Add(mod);
                continue;
            }

            if (mod.IsShare)
            {
                if (!MoveShare(mod, destination, moved, failed)) stuck.Add(mod);
                continue;
            }

            if (Exists(destination))
            {
                failed.Add(new ModDisableFailure(mod.Name, ModMoveProblem.DestinationTaken, Path: destination));
                stuck.Add(mod);
                continue;
            }

            if (TryMove(mod.FolderPath, destination, mod.Name, failed))
                moved.Add(new ModMove(mod.FolderPath, destination));
            else
                stuck.Add(mod);
        }

        AppLog.Info("Disable", $"{(disable ? "disabled" : "enabled")} {moved.Count} mod(s), {failed.Count} failed");

        foreach (var move in moved) TryRemoveEmptyDisabledContainer(Path.GetDirectoryName(move.From));

        return new ModDisableOutcome(moved, failed) { Stuck = stuck };
    }

    //
    // Puts a previous run's moves back where they came from - the undo for Apply and
    // ResolveDuplicate. Walked in reverse, since a run that moved two things through the same path
    // (ResolveDuplicate keeping the disabled copy) only unwinds correctly last-move-first.
    //
    public static ModDisableOutcome Revert(IEnumerable<ModMove> moves, string? installPath = null) =>
        InstallGate.Run(InstallWork.Undo, null, () => RevertInside(moves, installPath));

    private static ModDisableOutcome RevertInside(IEnumerable<ModMove> moves, string? installPath)
    {
        var pending = moves.ToList();
        if (pending.Count == 0) return ModDisableOutcome.Empty;

        ModInstallService.EnsureInstallNotInUse(ModInstallAction.Undo, installPath);

        var moved = new List<ModMove>();
        var failed = new List<ModDisableFailure>();

        for (var i = pending.Count - 1; i >= 0; i--)
        {
            var move = pending[i];
            var name = Path.GetFileName(move.To);

            if (!Exists(move.To) || Exists(move.From))
            {
                failed.Add(new ModDisableFailure(name, ModMoveProblem.ChangedSince));
                continue;
            }

            if (TryMove(move.To, move.From, name, failed))
            {
                moved.Add(new ModMove(move.To, move.From));
                if (File.Exists(move.From)) TidyUpToContainer(move.To);
            }
        }

        foreach (var move in moved) TryRemoveEmptyDisabledContainer(Path.GetDirectoryName(move.From));

        return new ModDisableOutcome(moved, failed);
    }

    //
    // The mod folders sitting in both a container and its ".disabled" sibling, matched on the exact
    // path rather than the name - so a client+server mod with only one half disabled, which is a
    // normal thing to do, isn't reported as a duplicate.
    //
    public static List<ModDuplicatePair> DuplicatePairs(IEnumerable<InstalledMod> mods)
    {
        var all = mods.ToList();
        var pairs = new List<ModDuplicatePair>();

        foreach (var enabled in all.Where(m => !m.IsDisabled))
        {
            if (DisabledModPaths.Counterpart(enabled.FolderPath) is not { } counterpart) continue;

            var disabled = all.FirstOrDefault(m =>
                m.IsDisabled
                && string.Equals(m.FolderPath, counterpart, StringComparison.OrdinalIgnoreCase)
                && string.Equals(m.Name, enabled.Name, StringComparison.OrdinalIgnoreCase));

            if (disabled is not null) pairs.Add(new ModDuplicatePair(enabled, disabled));
        }

        return pairs;
    }

    //
    // Settles a duplicate by keeping one copy and moving the other into a hidden
    // ".tcfmm-duplicates" folder in the install, stamped with the time and the container it came
    // from. Nothing is deleted, and the set-aside copy sits outside every mod container so SPT
    // ignores it and the scanner stops listing it. The returned moves undo through Revert.
    //
    public static ModDisableOutcome ResolveDuplicate(
        string installPath, ModDuplicatePair pair, bool keepEnabled, DateTimeOffset timestamp) =>
        InstallGate.Run(InstallWork.SortOutDuplicate, pair.Enabled.Name, () => ResolveDuplicateInside(installPath, pair, keepEnabled, timestamp));

    private static ModDisableOutcome ResolveDuplicateInside(
        string installPath, ModDuplicatePair pair, bool keepEnabled, DateTimeOffset timestamp)
    {
        ModInstallService.EnsureInstallNotInUse(ModInstallAction.SortOutDuplicate, installPath);

        var moved = new List<ModMove>();
        var failed = new List<ModDisableFailure>();

        var keep = keepEnabled ? pair.Enabled : pair.Disabled;
        var discard = keepEnabled ? pair.Disabled : pair.Enabled;

        var setAside = SetAsidePath(installPath, discard.FolderPath, timestamp);

        if (discard.IsShare)
        {
            if (!MoveShare(discard, setAside, moved, failed)) return new ModDisableOutcome(moved, failed);
        }
        else
        {
            if (!TryMove(discard.FolderPath, setAside, discard.Name, failed))
                return new ModDisableOutcome(moved, failed);

            moved.Add(new ModMove(discard.FolderPath, setAside));
        }

        TryHide(Path.Combine(installPath, DuplicatesFolderName));

        // Keeping the disabled copy means moving it into the container the discarded one just left.
        if (!keepEnabled && DisabledModPaths.Counterpart(keep.FolderPath) is { } destination)
        {
            if (keep.IsShare)
            {
                MoveShare(keep, destination, moved, failed);
            }
            else if (TryMove(keep.FolderPath, destination, keep.Name, failed))
            {
                moved.Add(new ModMove(keep.FolderPath, destination));
            }
        }

        AppLog.Info("Disable", $"resolved duplicate {keep.Name}; set aside {setAside}");

        return new ModDisableOutcome(moved, failed);
    }

    //
    // Moves install-relative mod folders (or loose files), given in their live form, into their
    // ".disabled" place or back, all or nothing: anything already at a destination refuses the lot, and
    // a move that fails part way puts back the ones already moved. One not at its source is skipped.
    //
    public static ModDisableOutcome MoveFolders(
        string installPath, IEnumerable<string> liveRelativeFolders, bool disable, string modName)
    {
        var moves = new List<ModMove>();

        foreach (var folder in liveRelativeFolders.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!DisabledModPaths.TryGetRelativeCounterpart(folder, out var aside)) continue;

            var live = FullPath(installPath, folder);
            var parked = FullPath(installPath, aside);
            var move = disable ? new ModMove(live, parked) : new ModMove(parked, live);

            if (Exists(move.From)) moves.Add(move);
        }

        if (moves.Count == 0) return ModDisableOutcome.Empty;

        var moved = new List<ModMove>();
        var failed = new List<ModDisableFailure>();

        if (moves.FirstOrDefault(m => Exists(m.To)) is { } clash)
        {
            failed.Add(new ModDisableFailure(modName, ModMoveProblem.DestinationTaken, Path: clash.To));
            return new ModDisableOutcome(moved, failed);
        }

        foreach (var move in moves)
        {
            if (TryMove(move.From, move.To, modName, failed))
            {
                moved.Add(move);
                continue;
            }

            for (var i = moved.Count - 1; i >= 0; i--) TryMove(moved[i].To, moved[i].From, modName, failed);

            return new ModDisableOutcome([], failed);
        }

        foreach (var move in moved) TryRemoveEmptyDisabledContainer(Path.GetDirectoryName(move.From));

        AppLog.Info("Disable", $"{modName}: {(disable ? "set aside" : "brought back")} {moved.Count} folder(s)");

        return new ModDisableOutcome(moved, failed);
    }

    // True for an install-relative path in a live client container - BepInEx\plugins or BepInEx\patchers.
    public static bool IsClientFile(string relativePath) =>
        DisabledModPaths.TryFindRelativeContainer(relativePath, out var container, out var disabled)
        && !disabled
        && !container.EndsWith("user/mods", StringComparison.OrdinalIgnoreCase);

    //
    // Moves install-relative files, given in their live form, into their ".disabled" place or back,
    // all or nothing: a file already at a destination refuses the lot, and a move that fails part
    // way puts back the ones already moved. A file not at its source is skipped.
    //
    public static ModDisableOutcome MoveFiles(
        string installPath, IEnumerable<string> liveRelativeFiles, bool disable, string modName)
    {
        var moves = new List<ModMove>();

        foreach (var file in liveRelativeFiles.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!DisabledModPaths.TryGetRelativeCounterpart(file, out var aside)) continue;

            var live = FullPath(installPath, file);
            var parked = FullPath(installPath, aside);
            var move = disable ? new ModMove(live, parked) : new ModMove(parked, live);

            if (File.Exists(move.From)) moves.Add(move);
        }

        var moved = new List<ModMove>();
        var failed = new List<ModDisableFailure>();

        if (moves.Count == 0) return ModDisableOutcome.Empty;

        if (moves.FirstOrDefault(m => Exists(m.To)) is { } clash)
        {
            failed.Add(new ModDisableFailure(modName, ModMoveProblem.DestinationTaken, Path: clash.To));
            return new ModDisableOutcome(moved, failed);
        }

        foreach (var move in moves)
        {
            if (TryMove(move.From, move.To, modName, failed))
            {
                moved.Add(move);
                continue;
            }

            for (var i = moved.Count - 1; i >= 0; i--)
            {
                if (TryMove(moved[i].To, moved[i].From, modName, failed)) TidyUpToContainer(moved[i].To);
            }

            return new ModDisableOutcome([], failed);
        }

        foreach (var move in moved) TidyUpToContainer(move.From);

        AppLog.Info("Disable", $"{modName}: {(disable ? "set aside" : "brought back")} {moved.Count} client file(s)");

        return new ModDisableOutcome(moved, failed);
    }

    private static string FullPath(string installPath, string relativePath) =>
        Path.Combine(installPath, relativePath.Replace('/', Path.DirectorySeparatorChar));

    // "<install>\.tcfmm-duplicates\20260824-121500_plugins_SomeMod" - the timestamp and container
    // keep two rounds of the same duplicate apart.
    private static string SetAsidePath(string installPath, string modPath, DateTimeOffset timestamp)
    {
        var trimmed = modPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var name = Path.GetFileName(trimmed);
        var container = Path.GetFileName(Path.GetDirectoryName(trimmed) ?? string.Empty);
        if (container.Length > 0) container = DisabledModPaths.Enabled(container);

        var prefix = $"{timestamp.ToLocalTime():yyyyMMdd-HHmmss}";
        var folder = container.Length > 0 ? $"{prefix}_{container}_{name}" : $"{prefix}_{name}";

        return Path.Combine(installPath, DuplicatesFolderName, folder);
    }

    private static void TryHide(string directory)
    {
        try
        {
            if (Directory.Exists(directory)) File.SetAttributes(directory, FileAttributes.Hidden);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // A visible folder is only untidy, not broken.
        }
    }

    //
    // Mod names present both in a live container and in its ".disabled" sibling - what a
    // half-completed move or a hand-edited install leaves behind.
    //
    public static IReadOnlyList<string> DuplicatedNames(IEnumerable<InstalledMod> mods) =>
        mods.GroupBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Any(m => m.IsDisabled) && g.Any(m => !m.IsDisabled))
            .Select(g => g.Key)
            .ToList();

    private static bool TryMove(string source, string destination, string modName, List<ModDisableFailure> failed)
    {
        try
        {
            var parent = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

            if (Directory.Exists(source)) Directory.Move(source, destination);
            else File.Move(source, destination);

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("Disable", $"couldn't move {source}: {ex.Message}");
            failed.Add(new ModDisableFailure(modName, ModMoveProblem.Refused, Detail: ex.Message));
            return false;
        }
    }

    private static bool Exists(string path) => Directory.Exists(path) || File.Exists(path);

    //
    // Moves only the files a share owns (OPEN-28) into the same places under destinationFolder, all or
    // nothing: a file already at a destination refuses the whole share, and a move that fails part way
    // puts back the ones already moved.
    //
    private static bool MoveShare(InstalledMod mod, string destinationFolder, List<ModMove> moved, List<ModDisableFailure> failed)
    {
        var files = (mod.OwnedFiles ?? [])
            .Select(f => f.Replace('/', Path.DirectorySeparatorChar))
            .Select(f => new ModMove(Path.Combine(mod.FolderPath, f), Path.Combine(destinationFolder, f)))
            .Where(m => File.Exists(m.From))
            .ToList();

        if (files.FirstOrDefault(m => Exists(m.To)) is { } clash)
        {
            failed.Add(new ModDisableFailure(mod.Name, ModMoveProblem.DestinationTaken, Path: clash.To));
            return false;
        }

        var done = new List<ModMove>();

        foreach (var file in files)
        {
            if (TryMove(file.From, file.To, mod.Name, failed))
            {
                done.Add(file);
                continue;
            }

            for (var i = done.Count - 1; i >= 0; i--)
            {
                if (TryMove(done[i].To, done[i].From, mod.Name, failed)) TidyUpToContainer(done[i].To);
            }

            return false;
        }

        foreach (var file in done) TidyUpToContainer(file.From);
        moved.AddRange(done);
        return true;
    }

    //
    // After a file has moved out of a mod folder: removes the folders it leaves empty, from the file's
    // own folder up to the mod folder, and an emptied .disabled container. Folders still holding
    // another mod's files are kept.
    //
    private static void TidyUpToContainer(string movedFrom)
    {
        var dir = Path.GetDirectoryName(movedFrom);

        while (dir is not null && !IsContainer(dir))
        {
            try
            {
                if (!Directory.Exists(dir) || Directory.EnumerateFileSystemEntries(dir).Any()) return;
                Directory.Delete(dir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return;
            }

            dir = Path.GetDirectoryName(dir);
        }

        TryRemoveEmptyDisabledContainer(dir);
    }

    private static bool IsContainer(string dir)
    {
        var path = DisabledModPaths.ToRelative(dir).TrimEnd('/');
        return DisabledModPaths.TryFindRelativeContainer(path, out var container, out _) && container.Length == path.Length;
    }

    // A ".disabled" container left behind with nothing in it is removed, so an install with no
    // disabled mods doesn't keep the folders around.
    internal static void TryRemoveEmptyDisabledContainer(string? container)
    {
        if (container is null || !DisabledModPaths.IsDisabled(container) || !Directory.Exists(container)) return;

        try
        {
            if (!Directory.EnumerateFileSystemEntries(container).Any()) Directory.Delete(container);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Leaving an empty folder behind is harmless.
        }
    }
}
