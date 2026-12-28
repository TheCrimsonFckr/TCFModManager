using System.Text.Json;
using System.Text.Json.Serialization;
using TCFModManager.Core.Models;

namespace TCFModManager.Core.Services;

// How long removed mods are kept in the holding folder (R11, D27). Default FourteenDays (R15).
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RemovedModsRetention
{
    DeleteStraightAway,
    OneDay,
    SevenDays,
    FourteenDays,
    ThirtyDays,
    UntilCleared,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RemovalKind
{
    // Remove on a mod this app installed: its recorded files.
    AppInstalled,

    // Remove on a mod installed by hand: its whole folder(s).
    HandInstalled,

    // The removal half of an update: the previous version's files, before the new ones are placed.
    ReplacedByUpdate,
}

// What a removal did with one path - one line of the trail (D26).
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RemovalOutcome
{
    // Moved out of the install into the holding folder.
    Moved,

    // Recorded, but not on disk any more.
    AlreadyGone,

    // Left in place: another mod's record lists it too (D9).
    KeptOwnedByAnotherMod,

    // Left in place: not what was installed any more - changed by the user, another mod or a reused folder (D21).
    KeptChangedSinceInstall,

    // Left in place: a config the update couldn't copy aside, or one of the user's own documents.
    KeptForTheUser,

    // Left in place: failed one of InstallPathGuard's checks (Refusal says which).
    Refused,

    // The move itself failed - the operating system's reason is in the log.
    Failed,

    // A file this mod had replaced was put back (D22).
    OriginalRestored,

    // A replaced file was not put back because something now occupies its path; the original is in the holding folder.
    OriginalNotRestoredOccupied,

    // An earlier copy of the same mod, proven by its GUID (R16): kept in the holding folder, not put back.
    OriginalHeldSameMod,

    // A replaced file's kept copy was missing from Data.
    OriginalMissing,
}

public sealed record RemovalEntry(string Path, RemovalOutcome Outcome, PathRefusal? Refusal = null);

//
// removal.json in each holding folder - exactly what one removal did, so it can be shown, logged and
// undone (D23, D26, D28).
//
public sealed class RemovalLog
{
    public int SchemaVersion { get; init; } = 1;

    public required string Id { get; init; }

    public required RemovalKind Kind { get; init; }

    public required string ModName { get; init; }

    public required DateTimeOffset RemovedAt { get; init; }

    public required string InstallPath { get; init; }

    // The record that was removed, for an app-installed mod - what Undo puts back.
    public InstalledModRecord? Record { get; init; }

    public List<RemovalEntry> Entries { get; init; } = [];

    // Where the removal moved the mod's configs (Data\LegacyConfigs\...), so Undo can bring them back.
    public string? ConfigsKeptFolder { get; set; }

    // The mod's folders a removal had to leave because they still hold files the mod didn't install
    // (a file the user added, say), install-relative. The Installed page marks those folders' cards.
    public List<string> FoldersLeft { get; set; } = [];

    // True from the start of a removal until it ends. Found at the next start, it was cut off.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool InProgress { get; set; }

    // What a hand-installed mod's removal is to move, install-relative.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Planned { get; set; }

    // Set, with InProgress, while the version held here is being gone back to. Found at the next start,
    // that was cut off.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public GoingBack? GoingBack { get; set; }

    // True once Undo has put this removal back.
    public bool Undone { get; set; }

    // Set when this removal was one of several made together (OPEN-31 R2: a mod and its addons), so
    // Undo puts them all back as one. BatchLead names the mod the others went with.
    public string? BatchId { get; init; }

    public string? BatchLead { get; init; }

    [JsonIgnore]
    public bool IsBatchLead => BatchId is not null && string.Equals(BatchLead, ModName, StringComparison.Ordinal);
}

// The version a Go back is leaving, as its record was before: which install of the mod, and whether it was partly installed.
public sealed record GoingBack(DateTimeOffset InstalledAt, bool Incomplete);

// Removals made together and undone together: a mod and the addons removed with it (OPEN-31 R2).
public sealed record RemovalBatch(string Id, string Lead)
{
    public static RemovalBatch For(string lead) => new(System.Guid.NewGuid().ToString("N"), lead);
}

// What Clear removed mods did: how many held removals went and how many are still there, in bytes too.
public sealed record ClearedRemovals(int Deleted, int Left, long FreedBytes, long LeftBytes);

//
// The holding folder: <install>\.tcfmm-removed\<time>_<mod>\, with files\ (what left the install, at
// its install-relative path), originals\ (the copies this mod had kept of files it replaced, at their
// path under Data) and removal.json (D23). A rename on the install's own drive, so even a large mod
// moves instantly.
//
// Deleting from here - retention, Clear, Delete straight away - is the only place the app deletes mod
// files outright, and it never deletes outside this folder: every delete is checked to be strictly
// inside it, and a folder holding a link is left alone rather than walked.
//
public sealed class RemovedMods(Func<RemovedModsRetention>? retention = null)
{
    public const string FolderName = ".tcfmm-removed";
    public const string LogName = "removal.json";
    public const string FilesFolder = "files";
    public const string OriginalsFolder = "originals";

    internal static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    private readonly Func<RemovedModsRetention> _retention =
        retention ?? (() => new SettingsService().Load().RemovedModsRetention);

    public static string Root(string installPath) => Path.Combine(installPath, FolderName);

    // Starts a removal: makes its folder with its removal.json and returns it. Nothing has moved yet.
    public static RemovalSession Begin(
        string installPath, string modName, RemovalKind kind, InstalledModRecord? record, RemovalBatch? batch = null,
        IReadOnlyList<string>? planned = null, string? configsFolder = null)
    {
        var root = Root(installPath);
        Directory.CreateDirectory(root);
        TryHide(root);

        var stamp = DateTimeOffset.Now;
        var id = $"{stamp:yyyyMMdd-HHmmss-fff}_{SafeName(modName)}";
        var folder = Path.Combine(root, id);
        for (var n = 2; Directory.Exists(folder); n++) folder = Path.Combine(root, $"{id}-{n}");

        Directory.CreateDirectory(folder);

        var session = new RemovalSession(installPath, folder, new RemovalLog
        {
            Id = Path.GetFileName(folder),
            Kind = kind,
            ModName = modName,
            RemovedAt = stamp,
            InstallPath = InstallStamp.Of(installPath),
            Record = record,
            BatchId = batch?.Id,
            BatchLead = batch?.Lead,
            ConfigsKeptFolder = configsFolder,
            Planned = planned is null ? null : [.. planned],
            InProgress = true,
        });

        try
        {
            session.Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DeleteHeld(installPath, folder);
            throw;
        }

        return session;
    }

    //
    // Writes the trail, logs every line of it, and - when the setting is Delete straight away - deletes
    // this removal's folder as the last step. Returns the folder, or null once it has been deleted. The
    // version an update replaced stays until the new one is in: see LetReplacedGo.
    //
    public string? Finish(RemovalSession session)
    {
        foreach (var entry in session.Log.Entries)
        {
            AppLog.Info("Remove",
                $"{session.Log.ModName}: {entry.Path} - {entry.Outcome}{(entry.Refusal is { } r ? $" ({r})" : "")}");
        }

        session.Log.InProgress = false;
        session.Log.Planned = null;
        session.Save();

        if (session.Log.Kind != RemovalKind.ReplacedByUpdate && _retention() == RemovedModsRetention.DeleteStraightAway)
        {
            DeleteHeld(session.InstallPath, session.Folder);
            return null;
        }

        return session.Folder;
    }

    // Once an update, or going back, is in: under Delete straight away, deletes the versions of the mod
    // it replaced. True under that setting.
    public bool LetReplacedGo(string installPath, int modId, bool isAddon)
    {
        if (_retention() != RemovedModsRetention.DeleteStraightAway) return false;

        foreach (var (folder, log) in List(installPath))
        {
            if (log is { Kind: RemovalKind.ReplacedByUpdate, InProgress: false, Record: { } record }
                && record.ModId == modId && record.IsAddon == isAddon)
            {
                DeleteHeld(installPath, folder);
            }
        }

        return true;
    }

    // Every removal still held for this install, newest first. Folders with no readable log are skipped.
    public static List<(string Folder, RemovalLog Log)> List(string installPath)
    {
        var root = Root(installPath);
        if (!Directory.Exists(root)) return [];

        var found = new List<(string, RemovalLog)>();

        foreach (var folder in Directory.EnumerateDirectories(root))
        {
            if (ReadLog(folder) is { } log) found.Add((folder, log));
        }

        return [.. found.OrderByDescending(f => f.Item2.RemovedAt)];
    }

    //
    // Every removal the user made in this install that can still be undone, newest first (D28). An
    // update's removal half, one already undone and one from another install are left out. Any of
    // them can be undone in any order: Undo only ever puts things back into free paths.
    //
    public static List<(string Folder, RemovalLog Log)> Undoable(string installPath)
    {
        return
        [
            .. List(installPath).Where(r =>
                r.Log.Kind != RemovalKind.ReplacedByUpdate
                && r.Log is { Undone: false, InProgress: false }
                && InstallStamp.Matches(StampOrNull(r.Log.InstallPath), installPath)),
        ];
    }

    // Every removal in this install that hasn't ended, oldest first.
    public static List<(string Folder, RemovalLog Log)> Interrupted(string installPath)
    {
        var root = Root(installPath);
        if (!Directory.Exists(root)) return [];

        var found = new List<(string Folder, RemovalLog Log)>();

        foreach (var folder in Directory.EnumerateDirectories(root))
        {
            if (BriefOf(folder) is { InProgress: true } brief && InstallStamp.Matches(brief.Stamp, installPath) && ReadLog(folder) is { } log)
                found.Add((folder, log));
        }

        return [.. found.OrderBy(f => f.Log.RemovedAt)];
    }

    //
    // The undoable removal held in folder, together with every other removal made in the same batch,
    // the lead first - what one Undo puts back. Empty when folder's removal can't be undone.
    //
    public static List<(string Folder, RemovalLog Log)> BatchOf(string installPath, string folder)
    {
        var undoable = Undoable(installPath);
        var picked = undoable.FirstOrDefault(u => string.Equals(u.Folder, folder, StringComparison.OrdinalIgnoreCase));

        if (picked.Folder is null) return [];
        if (picked.Log.BatchId is not { } batch) return [picked];

        return
        [
            .. undoable
                .Where(u => u.Log.BatchId == batch)
                .OrderByDescending(u => u.Log.IsBatchLead)
                .ThenBy(u => u.Log.RemovedAt),
        ];
    }

    // The most recent of those, if any.
    public static (string Folder, RemovalLog Log)? LatestUndoable(string installPath) =>
        Undoable(installPath) is [var latest, ..] ? latest : null;

    //
    // The newest update of this mod in this install whose replaced version is still held, not yet
    // gone back to, and not the version now installed - what "Go back to" puts back
    // (ModInstallService.RevertUpdate). A version that was only partly installed comes after every
    // whole one. Asked each time a mod's right-click menu opens, so it goes by a few facts per held
    // removal, remembered while its log is unchanged, and reads the whole log only for the match.
    //
    public static (string Folder, RemovalLog Log)? LatestReplaced(string installPath, int modId, bool isAddon, string currentVersion)
    {
        var root = Root(installPath);
        if (!Directory.Exists(root)) return null;

        var match = Directory.EnumerateDirectories(root)
            .Select(folder => (Folder: folder, Brief: BriefOf(folder)))
            .Where(h => h.Brief is { Kind: RemovalKind.ReplacedByUpdate, Undone: false, InProgress: false, ModId: { } id } b
                && id == modId && b.IsAddon == isAddon
                && !string.Equals(b.Version, currentVersion, StringComparison.OrdinalIgnoreCase)
                && InstallStamp.Matches(b.Stamp, installPath))
            .OrderBy(h => h.Brief!.Incomplete)
            .ThenByDescending(h => h.Brief!.RemovedAt)
            .FirstOrDefault();

        return match.Folder is not null && ReadLog(match.Folder) is { } log ? (match.Folder, log) : null;
    }

    private sealed record Brief(RemovalKind Kind, bool Undone, bool InProgress, int? ModId, bool IsAddon, string? Version, bool Incomplete, string? Stamp, DateTimeOffset RemovedAt);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime Written, long Length, Brief? Brief)> Briefs =
        new(StringComparer.OrdinalIgnoreCase);

    private static Brief? BriefOf(string folder)
    {
        var path = Path.Combine(folder, LogName);
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return null;
            if (Briefs.TryGetValue(path, out var known) && known.Written == info.LastWriteTimeUtc && known.Length == info.Length)
                return known.Brief;

            var brief = ReadLog(folder) is { } log
                ? new Brief(log.Kind, log.Undone, log.InProgress, log.Record?.ModId, log.Record?.IsAddon ?? false, log.Record?.Version, log.Record?.Incomplete ?? false,
                    StampOrNull(log.InstallPath), log.RemovedAt)
                : null;
            Briefs[path] = (info.LastWriteTimeUtc, info.Length, brief);
            return brief;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // How long a held removal is kept; null for as long as the user keeps it.
    public static TimeSpan? KeepFor(RemovedModsRetention retention) => retention switch
    {
        RemovedModsRetention.DeleteStraightAway => TimeSpan.Zero,
        RemovedModsRetention.OneDay => TimeSpan.FromDays(1),
        RemovedModsRetention.SevenDays => TimeSpan.FromDays(7),
        RemovedModsRetention.FourteenDays => TimeSpan.FromDays(14),
        RemovedModsRetention.ThirtyDays => TimeSpan.FromDays(30),
        _ => null,
    };

    private static string? StampOrNull(string path)
    {
        try { return InstallStamp.Of(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    // Deletes held removals older than the retention (D27), except those still needed. Run at startup.
    public int Prune(string installPath, DateTimeOffset now, Func<RemovalLog, bool>? needed = null)
    {
        if (KeepFor(_retention()) is not { } keepFor) return 0;

        var deleted = 0;

        foreach (var (folder, log) in List(installPath))
        {
            if (log.InProgress && now - log.RemovedAt < TimeSpan.FromDays(1)) continue;
            if (now - log.RemovedAt < keepFor || needed?.Invoke(log) == true) continue;
            if (DeleteHeld(installPath, folder)) deleted++;
        }

        return deleted;
    }

    //
    // Deletes every held removal for this install - the Clear removed mods button. Waits for a change
    // under way, and leaves a removal that was cut off: it may hold the only copy of files the mod still
    // needs. What couldn't be deleted is counted as left.
    //
    public static ClearedRemovals Clear(string installPath) =>
        InstallGate.Run(InstallWork.Remove, null, () => ClearInside(installPath));

    private static ClearedRemovals ClearInside(string installPath)
    {
        var root = Root(installPath);
        if (!Directory.Exists(root)) return new ClearedRemovals(0, 0, 0, 0);

        var before = Size(installPath);
        var deleted = 0;
        var left = 0;

        foreach (var folder in Directory.EnumerateDirectories(root).ToList())
        {
            if (BriefOf(folder) is { InProgress: true })
            {
                AppLog.Warn("Remove", $"left {Path.GetFileName(folder)}: that removal was cut off and hasn't been settled");
                left++;
            }
            else if (DeleteHeld(installPath, folder))
            {
                deleted++;
            }
            else
            {
                left++;
            }
        }

        var after = Size(installPath);
        AppLog.Info("Remove", $"cleared removed mods: {deleted} deleted, {left} left, {before - after} byte(s) freed");
        return new ClearedRemovals(deleted, left, before - after, after);
    }

    // Bytes held for this install.
    public static long Size(string installPath)
    {
        var root = Root(installPath);
        if (!Directory.Exists(root)) return 0;

        try
        {
            return new DirectoryInfo(root)
                .EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                .Sum(f => f.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    public static RemovalLog? ReadLog(string folder)
    {
        var path = Path.Combine(folder, LogName);
        if (!File.Exists(path)) return null;

        try
        {
            return JsonSerializer.Deserialize<RemovalLog>(File.ReadAllText(path), Options);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("Remove", $"couldn't read {path}: {ex.Message}");
            return null;
        }
    }

    //
    // Deletes one held removal. Refuses anything not strictly inside this install's holding folder, and
    // a folder with a link anywhere inside it - that is left for the user rather than walked.
    //
    internal static bool DeleteHeld(string installPath, string folder)
    {
        try
        {
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Root(installPath))) + Path.DirectorySeparatorChar;
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));

            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || full.Length <= root.Length)
            {
                AppLog.Warn("Remove", $"refused to delete {folder}: not inside {root}");
                return false;
            }

            if (InstallPathGuard.IsLink(full) || InstallPathGuard.FirstLink(full) is not null)
            {
                AppLog.Warn("Remove", $"left {folder} in place: it is or holds a link");
                return false;
            }

            Directory.Delete(full, recursive: true);
            AppLog.Info("Remove", $"deleted the held removal {Path.GetFileName(full)}");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            AppLog.Warn("Remove", $"couldn't delete {folder}: {ex.Message}");
            return false;
        }
    }

    private static string SafeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) || c == ' ' ? '_' : c).ToArray()).Trim('_');
        if (cleaned.Length > 60) cleaned = cleaned[..60];
        return cleaned.Length == 0 ? "mod" : cleaned;
    }

    private static void TryHide(string directory)
    {
        try
        {
            var info = new DirectoryInfo(directory);
            if (!info.Attributes.HasFlag(FileAttributes.Hidden)) info.Attributes |= FileAttributes.Hidden;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }
    }
}

//
// One removal in progress: moves things into its holding folder and collects the trail.
//
public sealed class RemovalSession(string installPath, string folder, RemovalLog log)
{
    public string InstallPath { get; } = installPath;
    public string Folder { get; } = folder;
    public RemovalLog Log { get; } = log;

    public void Save() =>
        SafeFile.WriteText(Path.Combine(Folder, RemovedMods.LogName), JsonSerializer.Serialize(Log, RemovedMods.Options));

    // Part way through, where not being able to write it is no reason to stop.
    public void TrySave()
    {
        try { Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("Remove", $"{Log.ModName}: couldn't update {RemovedMods.LogName}: {ex.Message}");
        }
    }

    // What is in files\ now: the planned paths that are there, or every file when nothing was planned.
    public List<string> HeldPaths()
    {
        var files = Path.Combine(Folder, RemovedMods.FilesFolder);
        if (!Directory.Exists(files)) return [];

        if (Log.Planned is { } planned)
            return [.. planned.Where(p => Path.Exists(Path.Combine(files, p.Replace('/', Path.DirectorySeparatorChar))))];

        return
        [
            .. Directory.EnumerateFiles(files, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(files, f).Replace('\\', '/')),
        ];
    }

    public void Note(string path, RemovalOutcome outcome, PathRefusal? refusal = null) =>
        Log.Entries.Add(new RemovalEntry(path, outcome, refusal));

    // Moves a file from the install into files\<install-relative path>. Never overwrites.
    public void MoveFileIn(string fullSource, string installRelative)
    {
        var destination = Path.Combine(Folder, RemovedMods.FilesFolder, installRelative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Move(fullSource, destination, overwrite: false);
    }

    // Moves a whole folder (a hand-installed mod) from the install into files\<install-relative path>.
    public void MoveFolderIn(string fullSource, string installRelative)
    {
        var destination = Path.Combine(Folder, RemovedMods.FilesFolder, installRelative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        Directory.Move(fullSource, destination);
    }

    //
    // Moves a kept original out of Data into originals\<its path under Data>. A file move, so it works
    // across drives when the app's Data isn't on the install's drive.
    //
    public void MoveOriginalIn(string dataRelative)
    {
        var source = Path.Combine(AppPaths.DataDirectory, dataRelative.Replace('/', Path.DirectorySeparatorChar));
        var destination = Path.Combine(Folder, RemovedMods.OriginalsFolder, dataRelative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Move(source, destination, overwrite: false);
    }
}
