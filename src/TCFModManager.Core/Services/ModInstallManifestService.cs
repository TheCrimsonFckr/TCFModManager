using TCFModManager.Core.Models;

namespace TCFModManager.Core.Services;

// 
// Loads/saves the ModInstallManifest as JSON under &lt;app folder&gt;\Data\installedMods.json.
// A corrupt or hand-edited manifest is replaced by its newest good backup, or falls back to an empty
// one when there is none (see DamagedFiles).
// 
public sealed class ModInstallManifestService
{
    private static readonly object Sync = new();

    private readonly JsonFile<ModInstallManifest> _file;

    public ModInstallManifestService(string? filePath = null) =>
        _file = new JsonFile<ModInstallManifest>(
            filePath ?? Path.Combine(AppPaths.DataDirectory, "installedMods.json"), JsonFileOptions.Indented, keepBackups: true);

    // Where the manifest lives - the install journal keeps its notes beside it (InstallJournal.Beside).
    public string FilePath => _file.FilePath;

    public ModInstallManifest Load()
    {
        lock (Sync)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var manifest = _file.Read() ?? new ModInstallManifest();
            AppLog.Debug("Manifest", $"read {(File.Exists(_file.FilePath) ? new FileInfo(_file.FilePath).Length : 0)} bytes in {clock.Elapsed.TotalMilliseconds:0} ms");
            return manifest;
        }
    }

    /// <summary>The manifest as last loaded while installedMods.json is unchanged, for reading only - never
    /// change what this returns; Change/ChangeIf are for changes.</summary>
    public ModInstallManifest Snapshot() => JsonFileCache.Shared(_file.FilePath, Load);

    public bool ChangeIf(Func<ModInstallManifest, bool> change)
    {
        lock (Sync)
        {
            var manifest = Load();
            if (!change(manifest)) return false;

            Save(manifest);
            return true;
        }
    }

    public void Change(Action<ModInstallManifest> change) =>
        ChangeIf(manifest =>
        {
            change(manifest);
            return true;
        });

    //
    // An install moved or renamed (Chris, 2026-10-12: "G:\Single Player Tarkov 4.1" became "...4.1
    // Server") leaves every record stamped with a path that no longer exists, and removal and update
    // then refuse them all as belonging to another install (D17). A record is re-stamped to this
    // install when the path it names is gone and either this app sits inside this install - so its
    // records can only have been made here - or every file it placed is here. A stamped path that
    // still exists is another install and is never touched. Returns how many records moved.
    //
    //
    // Fills in the slug of every addon record written before slugs were stored (OPEN-31), from
    // slugFor(addonId). Saves only when something changed; returns how many records it filled.
    //
    public int FillAddonSlugs(Func<int, string?> slugFor)
    {
        var filled = 0;
        if (!Snapshot().Mods.Any(r => r.IsAddon && string.IsNullOrWhiteSpace(r.Slug) && slugFor(r.ModId) is { Length: > 0 })) return 0;

        ChangeIf(manifest =>
        {
            foreach (var record in manifest.Mods.Where(r => r.IsAddon && string.IsNullOrWhiteSpace(r.Slug)))
            {
                if (slugFor(record.ModId) is not { Length: > 0 } slug) continue;

                record.Slug = slug.Trim();
                filled++;
            }

            return filled > 0;
        });

        return filled;
    }

    //
    // Drops every addon record this app installed into this install, stamped with it, none of whose
    // files are on disk live or disabled. Saves only when something changed; returns the names dropped.
    //
    public IReadOnlyList<string> DropAddonsWithNoFiles(string installPath)
    {
        if (string.IsNullOrWhiteSpace(installPath) || !Directory.Exists(installPath)) return [];

        var gone = new List<InstalledModRecord>();

        bool Gone(InstalledModRecord r) =>
            r is { IsAddon: true, IsAppManaged: true, Files.Count: > 0 }
            && InstallStamp.Matches(r.InstallPath, installPath)
            && !r.Files.Any(f => DisabledModPaths.OnDisk(installPath, f));

        if (!Snapshot().Mods.Any(Gone)) return [];

        ChangeIf(manifest =>
        {
            gone.AddRange(manifest.Mods.Where(Gone));

            if (gone.Count == 0) return false;

            manifest.Mods.RemoveAll(gone.Contains);
            return true;
        });

        return [.. gone.Select(r => r.Name)];
    }

    //
    // Marks or clears the addon records disabled together with their parent (OPEN-31 R5). Saves only
    // when something changed; returns how many records changed.
    //
    public int SetDisabledWithParent(IEnumerable<int> addonIds, bool value) =>
        SetAddonFlag(addonIds, value, r => r.DisabledWithParent, (r, v) => r.DisabledWithParent = v);

    // The same for addons disabled because no version of them fit their mod's new version (OPEN-32 D11).
    public int SetDisabledForFit(IEnumerable<int> addonIds, bool value) =>
        SetAddonFlag(addonIds, value, r => r.DisabledForFit, (r, v) => r.DisabledForFit = v);

    // OPEN-37 D2: records, moves or (null) clears the mod version an addon was installed anyway against.
    public bool SetFitOverride(int addonId, string? modVersion)
    {
        var value = string.IsNullOrWhiteSpace(modVersion) ? null : modVersion.Trim();

        return ChangeIf(manifest =>
        {
            if (manifest.Find(addonId, isAddon: true) is not { } record || record.FitOverride == value) return false;

            record.FitOverride = value;
            return true;
        });
    }

    private int SetAddonFlag(
        IEnumerable<int> addonIds, bool value, Func<InstalledModRecord, bool> get, Action<InstalledModRecord, bool> set)
    {
        var ids = addonIds.ToHashSet();
        if (ids.Count == 0) return 0;

        var changed = 0;

        ChangeIf(manifest =>
        {
            foreach (var record in manifest.Mods.Where(r => r.IsAddon && ids.Contains(r.ModId) && get(r) != value))
            {
                set(record, value);
                changed++;
            }

            return changed > 0;
        });

        return changed;
    }

    public int AdoptMovedInstall(string installPath)
    {
        if (string.IsNullOrWhiteSpace(installPath) || !Directory.Exists(installPath)) return 0;

        var current = InstallStamp.Of(installPath);
        var appInside = InstallStamp.AppIsInside(installPath);
        var moved = new List<string>();

        ChangeIf(manifest =>
        {
            foreach (var record in manifest.Mods)
            {
                if (record.InstallPath is not { } stamped) continue;
                if (string.Equals(stamped, current, StringComparison.OrdinalIgnoreCase)) continue;

                if (!WinePaths.Same(stamped, installPath))
                {
                    if (Directory.Exists(stamped)) continue;

                    var filesHere = record.Files.Count > 0
                        && record.Files.All(f => File.Exists(Path.Combine(installPath, f.Replace('/', Path.DirectorySeparatorChar))));
                    if (!appInside && !filesHere) continue;
                }

                moved.Add($"{record.Name} ({stamped})");
                record.InstallPath = current;
            }

            return moved.Count > 0;
        });

        if (moved.Count == 0) return 0;

        AppLog.Info("Install", $"re-stamped {moved.Count} records to {current}, their install having moved: {string.Join(", ", moved)}");
        return moved.Count;
    }

    public void Save(ModInstallManifest manifest)
    {
        lock (Sync) _file.Write(manifest);
    }

    //
    // Creates or updates a manually-confirmed installed version for a matched mod - the Installed
    // page's "confirm/select/override version" and "mark up to date" actions all funnel through here.
    // If an app-managed record already exists (this app installed the mod itself), only its Version/
    // VersionId move - Files/Folders/IsAppManaged are carried over unchanged, since nothing about
    // what's on disk changed. Otherwise a fresh IsAppManaged: false record is written with no Files,
    // so it stays outside the app's own uninstall path.
    //
    public InstalledModRecord SetManualVersion(
        int modId, string? guid, string name, string version, int? versionId, IReadOnlyList<string> folders,
        bool isAddon = false) =>
        SetVersion(modId, guid, name, version, versionId, folders, isAddon, sameFiles: true);

    // sameFiles keeps an addon's disabled and installed-anyway marks.
    private InstalledModRecord SetVersion(
        int modId, string? guid, string name, string version, int? versionId, IReadOnlyList<string> folders,
        bool isAddon, bool sameFiles)
    {
        InstalledModRecord? made = null;

        Change(manifest =>
        {
            var existing = manifest.Mods.FirstOrDefault(m => m.ModId == modId && m.IsAddon == isAddon);

            made = new InstalledModRecord
            {
                ModId = modId,
                IsAddon = isAddon,
                Guid = guid ?? existing?.Guid,
                Name = existing?.Name ?? name,
                VersionId = versionId ?? existing?.VersionId,
                Version = version,
                InstalledAt = existing?.InstalledAt ?? DateTimeOffset.UtcNow,
                Files = existing?.Files ?? [],
                Folders = existing is { Folders.Count: > 0 } ? existing.Folders : folders.ToList(),
                Incomplete = existing?.Incomplete ?? false,
                IsAppManaged = existing?.IsAppManaged ?? false,
                Fingerprints = existing?.Fingerprints ?? [],
                InstallPath = existing?.InstallPath,
                Overwrote = existing?.Overwrote ?? [],
                EmptyFolders = existing?.EmptyFolders ?? [],
                CreatedFolders = existing?.CreatedFolders ?? [],
                Edition = existing?.Edition,
                Slug = existing?.Slug,
                DisabledWithParent = sameFiles && existing is { DisabledWithParent: true },
                DisabledForFit = sameFiles && existing is { DisabledForFit: true },
                FitOverride = sameFiles ? existing?.FitOverride : null,
            };

            manifest.Mods.RemoveAll(m => m.ModId == modId && m.IsAddon == isAddon);
            manifest.Mods.Add(made);
        });

        return made!;
    }

    //
    // Records a Monitor mode download the user has confirmed installing by hand.
    //
    // Over an app-managed record - a mod this app installed, then updated by hand - the record stays
    // app-managed and takes the download's file list. Keeping the old list would leave Remove
    // deleting the previous version's files and missing the new version's extras; the new list was
    // checked on disk by DownloadMatcher before the user was asked, so the app does know exactly what
    // is there. Anything else goes through SetManualVersion as an IsAppManaged: false record.
    //
    //
    // With installPath, every confirmed file still on disk is fingerprinted as it is now, so removal can
    // tell later whether it was changed (D21), and the record is stamped with that install (D17).
    // SPT's own files are never part of the record (D4).
    //
    public InstalledModRecord ConfirmDownload(DownloadedModRecord download, string? installPath = null)
    {
        var existing = Load().Mods.FirstOrDefault(m => m.ModId == download.ModId && m.IsAddon == download.IsAddon);

        if (existing is not { IsAppManaged: true })
        {
            return SetVersion(
                download.ModId, download.Guid, download.Name, download.Version, download.VersionId,
                download.ExpectedFolders, download.IsAddon, sameFiles: false);
        }

        var files = download.ExpectedFiles
            .Select(f => f.Path)
            .Where(p => !ProtectedInstallPaths.IsProtected(p))
            .ToList();

        var fingerprints = new List<FileFingerprint>();
        if (!string.IsNullOrWhiteSpace(installPath))
        {
            foreach (var path in files)
            {
                if (InstallPathGuard.CheckRecordedPath(installPath, path, out var full) is null
                    && FileFingerprint.Compute(full, path) is { } print)
                {
                    fingerprints.Add(print);
                }
            }
        }

        var record = new InstalledModRecord
        {
            ModId = download.ModId,
            IsAddon = download.IsAddon,
            Guid = download.Guid ?? existing.Guid,
            Name = existing.Name,
            VersionId = download.VersionId,
            Version = download.Version,
            InstalledAt = DateTimeOffset.UtcNow,
            Files = files,
            Folders = download.ExpectedFolders.Count > 0
                ? [.. download.ExpectedFolders]
                : InstalledModFolders.FromPlacedFiles(files),
            Incomplete = false,
            IsAppManaged = true,
            Edition = download.Edition ?? existing.Edition,

            // The originals an earlier install replaced are still in Data and still owed back.
            Fingerprints = fingerprints,
            InstallPath = string.IsNullOrWhiteSpace(installPath) ? existing.InstallPath : InstallStamp.Of(installPath),
            Overwrote = existing.Overwrote,
            EmptyFolders = existing.EmptyFolders,
            CreatedFolders = existing.CreatedFolders,
            Slug = existing.Slug,
        };

        Change(manifest =>
        {
            manifest.Mods.RemoveAll(m => m.ModId == download.ModId && m.IsAddon == download.IsAddon);
            manifest.Mods.Add(record);
        });

        return record;
    }

    //
    // Undoes SetManualVersion, dropping the record entirely so the mod goes back to auto-detecting
    // its version from the files on disk. No-op for an app-managed record - that reflects a real
    // install, and clearing it would misrepresent what this app actually placed.
    //
    public void ClearManualVersion(int modId, bool isAddon = false) =>
        ChangeIf(manifest =>
        {
            var existing = manifest.Mods.FirstOrDefault(m => m.ModId == modId && m.IsAddon == isAddon);
            if (existing is null || existing.IsAppManaged) return false;

            manifest.Mods.RemoveAll(m => m.ModId == modId && m.IsAddon == isAddon);
            return true;
        });
}
