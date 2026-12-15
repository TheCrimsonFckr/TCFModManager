using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TCFModManager.Core.Services;

/// <summary>One act's copies of the SPT profiles: a copy of each profile it changed, or one of the
/// older whole-folder copies (<see cref="IsWholeFolder"/>).</summary>
/// <param name="Path">The act's stamp, or the older copy's zip.</param>
/// <param name="TakenAt">When it was taken (local time).</param>
/// <param name="Reason">Why: one of the <see cref="ProfileBackups"/> reason words.</param>
/// <param name="Files">How many profiles it holds.</param>
/// <param name="Bytes">Its size on disk.</param>
public sealed record ProfileBackup(string Path, DateTime TakenAt, string Reason, int Files, long Bytes)
{
    /// <summary>What the act was about (mod, list or profile names), when the caller said.</summary>
    public string? Detail { get; init; }

    public IReadOnlyList<ProfileCopy> Copies { get; init; } = [];

    public bool IsWholeFolder { get; init; }
}

/// <summary>One profile's copy.</summary>
/// <param name="Path">The copy, or the older whole-folder zip that holds it.</param>
/// <param name="ProfileId">The profile's file name without .json.</param>
/// <param name="ProfileName">Its character name, when it could be read.</param>
/// <param name="InWholeFolder">Held in one of the older whole-folder zips.</param>
public sealed record ProfileCopy(string Path, string ProfileId, string? ProfileName, DateTime TakenAt, string Reason, string? Detail,
    long Bytes, bool InWholeFolder);

//
// OPEN-12 F4, from SSPTMM's ProfileBackups; per profile since OPEN-99.
//
// Copies of the SPT profiles (user/profiles under the server folder) taken before the app changes
// the install, so a profile left holding things the server no longer knows can be put back.
//
// Each profile is copied on its own, only when it changed since its last copy; all copies taken
// for one act share its stamp, so the act can be put back whole. The newest few are kept per
// profile. Restoring first copies what is there now, so a restore can itself be undone.
//
// Never a reason for an install not to go ahead: a copy that cannot be taken is logged and skipped.
//
// Only the profiles themselves (the .json files at the top of the profiles folder) are copied: SPT
// keeps copies of its own in a folder inside it (backup.json), never copied or written back.
//
// Copies made before OPEN-99 are zips of the whole folder. They are still listed and put back,
// whole or one profile at a time, and go once every profile in them has enough newer copies.
//
public sealed class ProfileBackups(string? root = null, int keep = 10)
{
    public const string BeforeInstall = "install";
    public const string BeforeRemove = "remove";
    public const string BeforeList = "list";
    public const string BeforeDisable = "disable";
    public const string BeforeRestore = "restore";
    public const string ByHand = "manual";

    // Before a profile is wiped or deleted from the Play page (SptDirectLaunch).
    public const string BeforeWipe = "wipe";
    public const string BeforeProfileDelete = "profile-delete";
    public const string BeforeClean = "clean";
    public const string BeforePutBack = "put-back";

    // OPEN-54 N27: before Find the broken mod turns server mods off.
    public const string BeforeSearch = "search";

    public string Root { get; } = root ?? System.IO.Path.Combine(AppPaths.DataDirectory, "profileBackups");

    public int Keep { get; } = Math.Max(1, keep);

    private readonly Lock _gate = new();

    /// <summary>The install's profiles folder, or null when it has none (no server found, or never run).</summary>
    public static string? ProfilesFolder(string? installPath)
    {
        if (!SptInstallationService.TryGetServerRoot(installPath, out var serverRoot)) return null;

        var folder = System.IO.Path.Combine(installPath!, serverRoot, "user", "profiles");
        return Directory.Exists(folder) ? folder : null;
    }

    /// <summary>Where, inside the profiles folder, SPT keeps its own backups ("backups"), as a
    /// relative path with '/' separators - or null when its backup config names a folder outside
    /// the profiles folder. Read from the server's backup.json; SPT's shipped default when that
    /// cannot be read.</summary>
    public static string? SptOwnBackupFolder(string installPath)
    {
        const string shippedDefault = "backups";

        if (!SptInstallationService.TryGetServerRoot(installPath, out var serverRoot)) return shippedDefault;

        var server = System.IO.Path.GetFullPath(System.IO.Path.Combine(installPath, serverRoot));
        var profiles = System.IO.Path.Combine(server, "user", "profiles");
        // SPT 4 keeps its configs in SPT_Data/configs, SPT 3 in SPT_Data/Server/configs.
        var config = new[]
            {
                System.IO.Path.Combine(server, "SPT_Data", "configs", "backup.json"),
                System.IO.Path.Combine(server, "SPT_Data", "Server", "configs", "backup.json"),
            }
            .FirstOrDefault(File.Exists);

        string? directory = null;
        try
        {
            if (config is not null)
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(config),
                    new System.Text.Json.JsonDocumentOptions { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true });
                if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                    && doc.RootElement.TryGetProperty("directory", out var value)
                    && value.ValueKind == System.Text.Json.JsonValueKind.String)
                {
                    directory = value.GetString();
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            AppLog.Debug("Profiles", $"couldn't read {config}: {ex.Message}");
        }

        if (string.IsNullOrWhiteSpace(directory)) return shippedDefault;

        // Relative to the server's folder, the way the server reads it ("./user/profiles/backups").
        var full = System.IO.Path.GetFullPath(System.IO.Path.Combine(server, directory.Replace('\\', '/')));
        var relative = System.IO.Path.GetRelativePath(profiles, full).Replace('\\', '/').TrimEnd('/');
        return relative == "." || relative.StartsWith("..", StringComparison.Ordinal) || System.IO.Path.IsPathRooted(relative)
            ? null
            : relative;
    }

    // Whether a path inside the profiles folder ('/' separators) is inside SPT's own backups.
    private static bool IsSptOwnBackup(string relative, string? sptBackups) =>
        sptBackups is not null
        && (relative.Equals(sptBackups, StringComparison.OrdinalIgnoreCase)
            || relative.StartsWith(sptBackups + "/", StringComparison.OrdinalIgnoreCase));

    /// <summary>The folder this install's copies are kept in.</summary>
    public string FolderFor(string installPath)
    {
        var full = System.IO.Path.GetFullPath(installPath).TrimEnd(System.IO.Path.DirectorySeparatorChar).ToUpperInvariant();
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(full)))[..12].ToLowerInvariant();
        return System.IO.Path.Combine(Root, key);
    }

    private const string CopySuffix = ".json.gz";
    private const string MetaSuffix = ".meta.json";
    private const string StampFormat = "yyyyMMdd-HHmmss-fff";

    private sealed record CopyMeta(string? Name, string? Detail);

    /// <summary>Copies every profile that changed since its last copy. Returns the act, or null when
    /// nothing needed copying or nothing could be.</summary>
    public ProfileBackup? BackupIfChanged(string installPath, string reason, string? detail = null)
    {
        try
        {
            lock (_gate) return Take(installPath, reason, detail, force: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            AppLog.Warn("Profiles", $"couldn't back up the SPT profiles before this change: {ex.Message}");
            return null;
        }
    }

    /// <summary>For changes that can't be undone otherwise (a wipe, a deleted profile): makes sure
    /// every profile has a copy as it is now. False when one could not be taken, and the change
    /// should not go ahead.</summary>
    public bool EnsureBackupBefore(string installPath, string reason, string? detail = null)
    {
        try
        {
            lock (_gate) Take(installPath, reason, detail, force: false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            AppLog.Warn("Profiles", $"couldn't back up the SPT profiles, so the {reason} was not done: {ex.Message}");
            return false;
        }
    }

    /// <summary>Copies every profile as it is now, changed or not, so the act holds them all and
    /// putting it back returns every profile to this moment. False when it could not be taken;
    /// <paramref name="backup"/> is null when there are no profiles.</summary>
    public bool TrySnapshot(string installPath, string reason, out ProfileBackup? backup)
    {
        try
        {
            lock (_gate) backup = Take(installPath, reason, null, force: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            AppLog.Warn("Profiles", $"couldn't back up the SPT profiles before the {reason}: {ex.Message}");
            backup = null;
            return false;
        }
    }

    /// <summary>Copies now, even when nothing changed: every profile, or the one named. Throws when it cannot.</summary>
    public ProfileBackup? BackupNow(string installPath, string? profileId = null)
    {
        lock (_gate) return Take(installPath, ByHand, null, force: true, only: profileId);
    }

    /// <summary>This install's acts, newest first, the older whole-folder copies among them.</summary>
    public IReadOnlyList<ProfileBackup> List(string installPath)
    {
        var folder = FolderFor(installPath);
        if (!Directory.Exists(folder)) return [];

        var acts = AllCopies(folder)
            .GroupBy(c => c.Stamp, StringComparer.Ordinal)
            .Select(g =>
            {
                var copies = g.OrderBy(c => c.Copy.ProfileName ?? c.Copy.ProfileId, StringComparer.CurrentCultureIgnoreCase).Select(c => c.Copy).ToList();
                var first = copies[0];
                return new ProfileBackup(g.Key, first.TakenAt, first.Reason, copies.Count, copies.Sum(c => c.Bytes))
                {
                    Detail = first.Detail,
                    Copies = copies,
                };
            })
            .Concat(WholeFolderCopies(installPath, folder))
            .OrderByDescending(b => b.TakenAt)
            .ThenByDescending(b => b.Path, StringComparer.Ordinal);

        return [.. acts];
    }

    /// <summary>One profile's copies, newest first, the older whole-folder copies holding it among them.</summary>
    public IReadOnlyList<ProfileCopy> CopiesOf(string installPath, string profileId)
    {
        var folder = FolderFor(installPath);
        if (!Directory.Exists(folder)) return [];

        var own = Directory.Exists(System.IO.Path.Combine(folder, profileId))
            ? CopiesIn(System.IO.Path.Combine(folder, profileId), profileId).Select(c => c.Copy)
            : [];

        var entry = profileId + ".json";
        var old = new List<ProfileCopy>();
        foreach (var zip in Directory.EnumerateFiles(folder, "*.zip"))
        {
            if (ParseWholeFolder(zip) is not { } name) continue;
            try
            {
                using var archive = ZipFile.OpenRead(zip);
                if (archive.GetEntry(entry) is { } found)
                    old.Add(new ProfileCopy(zip, profileId, null, name.TakenAt, name.Reason, null, found.CompressedLength, InWholeFolder: true));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                AppLog.Warn("Profiles", $"{System.IO.Path.GetFileName(zip)} could not be read: {ex.Message}");
            }
        }

        return [.. own.Concat(old).OrderByDescending(c => c.TakenAt).ThenByDescending(c => c.Path, StringComparer.Ordinal)];
    }

    /// <summary>Puts an act back: every profile it holds, after copying what is there now. Returns
    /// that copy (null when nothing had changed). Throws <see cref="ModInstallException"/> while the
    /// server or game runs from the install, or when the install has no SPT server.</summary>
    public ProfileBackup? Restore(ProfileBackup backup, string installPath)
    {
        ModInstallService.EnsureInstallNotInUse(ModInstallAction.RestoreProfiles, installPath);
        if (backup.IsWholeFolder) return RestoreWholeFolder(backup, installPath);

        var folder = ProfilesFolderOrThrow(installPath);
        lock (_gate)
        {
            var files = backup.Copies.Select(c => (Id: c.ProfileId, Bytes: Read(c))).ToList();
            var before = Take(installPath, BeforeRestore, null, force: false, spare: [.. backup.Copies.Select(c => c.Path)]);

            Directory.CreateDirectory(folder);
            foreach (var (id, bytes) in files) SafeFile.WriteBytes(System.IO.Path.Combine(folder, id + ".json"), bytes);

            AppLog.Info("Profiles", $"restored {files.Count} profile(s) from {backup.Path} into {folder}");
            return before;
        }
    }

    /// <summary>Puts one profile back, after copying it as it is now. Returns that copy (null when it
    /// had not changed). Throws as <see cref="Restore(ProfileBackup, string)"/> does.</summary>
    public ProfileBackup? RestoreProfile(ProfileCopy copy, string installPath)
    {
        ModInstallService.EnsureInstallNotInUse(ModInstallAction.RestoreProfiles, installPath);

        var folder = ProfilesFolderOrThrow(installPath);
        lock (_gate)
        {
            var bytes = Read(copy);
            var before = Take(installPath, BeforeRestore, copy.ProfileName, force: false, only: copy.ProfileId, spare: [copy.Path]);

            Directory.CreateDirectory(folder);
            SafeFile.WriteBytes(System.IO.Path.Combine(folder, copy.ProfileId + ".json"), bytes);

            AppLog.Info("Profiles", $"restored {copy.ProfileId} from {System.IO.Path.GetFileName(copy.Path)} into {folder}");
            return before;
        }
    }

    private static string ProfilesFolderOrThrow(string installPath)
    {
        if (!SptInstallationService.TryGetServerRoot(installPath, out var serverRoot))
            throw new ModInstallException(ModInstallFailure.NoInstallFolder);
        return System.IO.Path.Combine(installPath, serverRoot, "user", "profiles");
    }

    private static byte[] Read(ProfileCopy copy)
    {
        if (copy.InWholeFolder)
        {
            using var archive = ZipFile.OpenRead(copy.Path);
            var entry = archive.GetEntry(copy.ProfileId + ".json") ?? throw new InvalidDataException($"{copy.ProfileId}.json is not in {copy.Path}");
            using var stream = entry.Open();
            using var bytes = new MemoryStream();
            stream.CopyTo(bytes);
            return bytes.ToArray();
        }

        using (var file = File.OpenRead(copy.Path))
        using (var gzip = new GZipStream(file, CompressionMode.Decompress))
        using (var bytes = new MemoryStream())
        {
            gzip.CopyTo(bytes);
            return bytes.ToArray();
        }
    }

    private ProfileBackup? RestoreWholeFolder(ProfileBackup backup, string installPath)
    {
        if (!SptInstallationService.TryGetServerRoot(installPath, out var serverRoot))
            throw new ModInstallException(ModInstallFailure.NoInstallFolder);

        var folder = System.IO.Path.Combine(installPath, serverRoot, "user", "profiles");

        lock (_gate)
        {
            // Read in full first: taking the copy of what is there now may make room by deleting the
            // oldest copy - which can be this one (it is also spared, so it stays in the list).
            var full = System.IO.Path.GetFullPath(folder) + System.IO.Path.DirectorySeparatorChar;
            var sptBackups = SptOwnBackupFolder(installPath);
            var files = new List<(string Destination, byte[] Bytes)>();
            using (var archive = ZipFile.OpenRead(backup.Path))
            {
                // SPT's own backups are never written back (a copy taken before they were left out
                // still has them): SPT has pruned those since, and keeps its own count.
                foreach (var entry in archive.Entries.Where(e => !string.IsNullOrEmpty(e.Name)
                             && !IsSptOwnBackup(e.FullName.Replace('\\', '/'), sptBackups)))
                {
                    var destination = System.IO.Path.GetFullPath(System.IO.Path.Combine(folder, entry.FullName));
                    if (!destination.StartsWith(full, StringComparison.OrdinalIgnoreCase)) continue;

                    using var stream = entry.Open();
                    using var bytes = new MemoryStream();
                    stream.CopyTo(bytes);
                    files.Add((destination, bytes.ToArray()));
                }
            }

            var before = Directory.Exists(folder) ? Take(installPath, BeforeRestore, null, force: false, spare: [backup.Path]) : null;

            Directory.CreateDirectory(folder);
            foreach (var (destination, bytes) in files) SafeFile.WriteBytes(destination, bytes);

            AppLog.Info("Profiles", $"restored {System.IO.Path.GetFileName(backup.Path)} into {folder}");
            return before;
        }
    }

    private ProfileBackup? Take(string installPath, string reason, string? detail, bool force, string? only = null,
        IReadOnlyCollection<string>? spare = null)
    {
        if (ProfilesFolder(installPath) is not { } profiles) return null;

        var files = Directory.GetFiles(profiles, "*.json", SearchOption.TopDirectoryOnly)
            .Select(f => (Full: f, Id: System.IO.Path.GetFileNameWithoutExtension(f)))
            .Where(f => only is null || string.Equals(f.Id, only, StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f.Id, StringComparer.Ordinal)
            .ToList();
        if (files.Count == 0) return null;

        var folder = FolderFor(installPath);
        Directory.CreateDirectory(folder);
        File.WriteAllText(System.IO.Path.Combine(folder, "install.txt"), installPath);

        // Strictly after the newest copy, so the order of acts is the order they were taken even
        // within one millisecond (or with the clock set back).
        var now = DateTime.Now;
        now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMillisecond));
        if (NewestTakenAt(folder) is { } newest && newest >= now) now = newest.AddMilliseconds(1);
        var stamp = now.ToString(StampFormat, CultureInfo.InvariantCulture);

        var copies = new List<ProfileCopy>();
        foreach (var (full, id) in files)
        {
            // Read once: what is hashed is exactly what is written, even if SPT saves in between.
            var bytes = File.ReadAllBytes(full);
            var hash = Hash(bytes);
            var own = System.IO.Path.Combine(folder, id);
            if (!force && Directory.Exists(own) && CopiesIn(own, id).FirstOrDefault().Hash == hash) continue;

            Directory.CreateDirectory(own);
            var path = System.IO.Path.Combine(own, $"{stamp}_{reason}_{hash}{CopySuffix}");
            var temp = path + ".tmp";
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var gzip = new GZipStream(stream, CompressionLevel.Fastest))
            {
                gzip.Write(bytes);
            }

            File.Move(temp, path, overwrite: true);
            var name = NameOf(bytes);
            File.WriteAllText(MetaOf(path), JsonSerializer.Serialize(new CopyMeta(name, detail)));
            copies.Add(new ProfileCopy(path, id, name, now, reason, detail, new FileInfo(path).Length, InWholeFolder: false));
        }

        if (copies.Count == 0) return null;

        AppLog.Info("Profiles", $"backed up {copies.Count} profile(s) before {reason}{(detail is null ? "" : $" ({detail})")}: {stamp}");
        Prune(folder, spare ?? []);
        return new ProfileBackup(stamp, now, reason, copies.Count, copies.Sum(c => c.Bytes)) { Detail = detail, Copies = copies };
    }

    // The newest Keep per profile stay - and the copies in spare, which are being put back. An older
    // whole-folder copy goes once every profile in it has Keep newer copies of its own.
    private void Prune(string folder, IReadOnlyCollection<string> spare)
    {
        bool Spared(string path) => spare.Any(s => string.Equals(System.IO.Path.GetFullPath(s), System.IO.Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase));

        var newer = new Dictionary<string, List<DateTime>>(StringComparer.OrdinalIgnoreCase);
        foreach (var own in Directory.EnumerateDirectories(folder))
        {
            var id = System.IO.Path.GetFileName(own);
            var copies = CopiesIn(own, id).ToList();
            newer[id] = [.. copies.Select(c => c.Copy.TakenAt)];
            foreach (var (copy, _, _) in copies.Where(c => !Spared(c.Copy.Path)).Skip(Keep)) Delete(copy.Path, MetaOf(copy.Path));
        }

        foreach (var zip in Directory.EnumerateFiles(folder, "*.zip"))
        {
            if (Spared(zip) || ParseWholeFolder(zip) is not { } name) continue;

            List<string> ids;
            try
            {
                using var archive = ZipFile.OpenRead(zip);
                ids = [.. archive.Entries
                    .Where(e => !e.FullName.Contains('/') && e.FullName.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    .Select(e => System.IO.Path.GetFileNameWithoutExtension(e.FullName))];
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                continue;
            }

            if (ids.All(id => newer.TryGetValue(id, out var times) && times.Count(t => t > name.TakenAt) >= Keep)) Delete(zip);
        }
    }

    private static void Delete(params string[] paths)
    {
        foreach (var path in paths)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("Profiles", $"couldn't remove the old profile backup {System.IO.Path.GetFileName(path)}: {ex.Message}");
            }
        }
    }

    private static DateTime? NewestTakenAt(string folder)
    {
        var times = AllCopies(folder).Select(c => c.Copy.TakenAt)
            .Concat(Directory.EnumerateFiles(folder, "*.zip").Select(ParseWholeFolder).Where(n => n is not null).Select(n => n!.Value.TakenAt))
            .ToList();
        return times.Count == 0 ? null : times.Max();
    }

    private static IEnumerable<(ProfileCopy Copy, string Stamp, string Hash)> AllCopies(string folder) =>
        Directory.EnumerateDirectories(folder).SelectMany(own => CopiesIn(own, System.IO.Path.GetFileName(own)));

    // Newest first.
    private static IEnumerable<(ProfileCopy Copy, string Stamp, string Hash)> CopiesIn(string own, string id)
    {
        var found = new List<(ProfileCopy, string, string)>();
        foreach (var path in Directory.EnumerateFiles(own, "*" + CopySuffix))
        {
            if (ParseCopy(path) is not { } name) continue;

            CopyMeta? meta = null;
            try
            {
                if (File.Exists(MetaOf(path))) meta = JsonSerializer.Deserialize<CopyMeta>(File.ReadAllText(MetaOf(path)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                AppLog.Debug("Profiles", $"couldn't read {MetaOf(path)}: {ex.Message}");
            }

            found.Add((new ProfileCopy(path, id, meta?.Name, name.TakenAt, name.Reason, meta?.Detail, new FileInfo(path).Length, InWholeFolder: false),
                name.Stamp, name.Hash));
        }

        return found.OrderByDescending(c => c.Item1.TakenAt).ThenByDescending(c => c.Item1.Path, StringComparer.Ordinal);
    }

    private IEnumerable<ProfileBackup> WholeFolderCopies(string installPath, string folder)
    {
        var found = new List<ProfileBackup>();
        var sptBackups = SptOwnBackupFolder(installPath);
        foreach (var zip in Directory.EnumerateFiles(folder, "*.zip"))
        {
            if (ParseWholeFolder(zip) is not { } name) continue;

            int files;
            try
            {
                // What a restore would put back: a copy taken before SPT's own backups were left
                // out still holds them, and they are not counted.
                using var archive = ZipFile.OpenRead(zip);
                files = archive.Entries.Count(e => !string.IsNullOrEmpty(e.Name) && !IsSptOwnBackup(e.FullName.Replace('\\', '/'), sptBackups));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                AppLog.Warn("Profiles", $"{System.IO.Path.GetFileName(zip)} could not be read: {ex.Message}");
                continue;
            }

            found.Add(new ProfileBackup(zip, name.TakenAt, name.Reason, files, new FileInfo(zip).Length) { IsWholeFolder = true });
        }

        return found;
    }

    private static string MetaOf(string copy) => copy[..^CopySuffix.Length] + MetaSuffix;

    // The character's nickname, or info.username before one is chosen - as the Play card shows it.
    private static string? NameOf(byte[] profile)
    {
        try
        {
            using var doc = JsonDocument.Parse(profile, new JsonDocumentOptions { AllowTrailingCommas = true });
            var root = doc.RootElement;
            var nickname = Text(Get(Get(Get(root, "characters"), "pmc"), "Info"), "Nickname");
            return string.IsNullOrEmpty(nickname) ? Text(Get(root, "info"), "username") : nickname;
        }
        catch (JsonException)
        {
            return null;
        }

        static JsonElement? Get(JsonElement? element, string name) =>
            element is { ValueKind: JsonValueKind.Object } e && e.TryGetProperty(name, out var found) ? found : null;

        static string? Text(JsonElement? element, string name) =>
            Get(element, name) is { ValueKind: JsonValueKind.String } s ? s.GetString() : null;
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes))[..12].ToLowerInvariant();

    private static bool TryStamp(string text, out DateTime takenAt) =>
        DateTime.TryParseExact(text, StampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out takenAt);

    // "<stamp>_<reason>_<hash>.json.gz"
    private static (DateTime TakenAt, string Stamp, string Reason, string Hash)? ParseCopy(string path)
    {
        var file = System.IO.Path.GetFileName(path);
        if (!file.EndsWith(CopySuffix, StringComparison.OrdinalIgnoreCase)) return null;

        var parts = file[..^CopySuffix.Length].Split('_');
        if (parts.Length < 3 || !TryStamp(parts[0], out var takenAt)) return null;

        return (takenAt, parts[0], parts[1], parts[2]);
    }

    // The older whole-folder copies: "<stamp>_<reason>_<hash>[_n].zip"
    private static (DateTime TakenAt, string Reason, string Hash)? ParseWholeFolder(string zip)
    {
        var parts = System.IO.Path.GetFileNameWithoutExtension(zip).Split('_');
        if (parts.Length < 3 || !TryStamp(parts[0], out var takenAt)) return null;

        return (takenAt, parts[1], parts[2]);
    }
}
