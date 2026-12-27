using System.Text.Json;
using System.Text.Json.Nodes;

namespace TCFModManager.Core.Services;

public static class DataFolderMigration
{
    public enum Outcome
    {
        Nothing,
        Renamed,
        BothKept,
        Failed,
        Merged,
        SetAside,
    }

    private sealed record MergeRule(string[] ItemKeys, string[] Maps);

    private static readonly IReadOnlyDictionary<string, MergeRule> MergeRules = new Dictionary<string, MergeRule>(StringComparer.Ordinal)
    {
        ["acceptedDependencyWarnings.json"] = new([], []),
        ["configUpdates.json"] = new(["ModId", "IsAddon", "At"], []),
        ["dismissedSptWarnings.json"] = new([], []),
        ["headlessAdviceKept.json"] = new([], []),
        [InstalledMods] = new(["ModId", "IsAddon"], []),
        ["modConfigs.json"] = new([], []),
        [ModGroups] = new(["Id"], ["Assignments"]),
        ["modLinks.json"] = new(["addonId"], ["folders"]),
        [ModLists] = new(["Id"], []),
        ["modNotes.json"] = new([], []),
        ["updateNotifications.json"] = new(["ModId", "IsAddon", "Version"], []),
    };

    private const string InstalledMods = "installedMods.json";
    private const string ModGroups = "modGroups.json";
    private const string ModLists = "modLists.json";

    public static readonly IReadOnlyList<(string Old, string New)> BesideExe =
    [
        ("Staging", "staging"),
    ];

    public static readonly IReadOnlyList<(string Old, string New)> Folders =
    [
        ("ConfigBaselines", "configBaselines"),
        ("GameLogs", "gameLogs"),
        ("LegacyConfigs", "legacyConfigs"),
        ("ProfileBackups", "profileBackups"),
        ("WebView2", "webView2"),
        ("config-backups", "configBackups"),
        ("install-journal", "installJournal"),
    ];

    public static readonly IReadOnlyList<(string Old, string New)> Files =
    [
        ("accepted_dependency_warnings.json", "acceptedDependencyWarnings.json"),
        ("addon_cache.json", "addonCache.json"),
        ("broken_mod_result.json", "brokenModResult.json"),
        ("broken_mod_search.json", "brokenModSearch.json"),
        ("config_updates.json", "configUpdates.json"),
        ("dependency_flags.json", "dependencyFlags.json"),
        ("dismissed_spt_warnings.json", "dismissedSptWarnings.json"),
        ("download-queue.json", "downloadQueue.json"),
        ("headless_advice.json", "headlessAdvice.json"),
        ("headless_advice_kept.json", "headlessAdviceKept.json"),
        ("installed-mods.json", "installedMods.json"),
        ("mod-links.json", "modLinks.json"),
        ("mod_cache.json", "modCache.json"),
        ("mod_configs.json", "modConfigs.json"),
        ("mod_footprints.json", "modFootprints.json"),
        ("mod_groups.json", "modGroups.json"),
        ("mod_lists.json", "modLists.json"),
        ("mod_notes.json", "modNotes.json"),
        ("profile-mod-ids.json", "profileModIds.json"),
        ("server_last_up.json", "serverLastUp.json"),
        ("spt_versions.json", "sptVersions.json"),
        ("update_notifications.json", "updateNotifications.json"),
    ];

    private const string BackupsFolder = "backups";
    private const string SetAsideFolder = "oldNames";

    private static readonly JsonNodeOptions AnyCase = new() { PropertyNameCaseInsensitive = true };

    public static void Run() => Run(AppContext.BaseDirectory, AppPaths.DataDirectory, AppPaths.DataRename);

    public static void Run(string appFolder, string dataFolder, Outcome dataRename = Outcome.Nothing)
    {
        Log(dataRename, appFolder, "Data", "data");

        foreach (var (old, @new) in BesideExe) Log(Settle(appFolder, old, @new, dataFolder), appFolder, old, @new);
        foreach (var (old, @new) in Folders) Log(Settle(dataFolder, old, @new, dataFolder), dataFolder, old, @new);

        var backups = Path.Combine(dataFolder, BackupsFolder);
        foreach (var (old, @new) in Files)
        {
            Log(Settle(dataFolder, old, @new, dataFolder), dataFolder, old, @new);
            Log(Settle(backups, old, @new, dataFolder), backups, old, @new);
        }
    }

    private static Outcome Settle(string parent, string oldName, string newName, string dataFolder)
    {
        var outcome = Rename(parent, oldName, newName);
        if (outcome != Outcome.BothKept) return outcome;

        var from = Path.Combine(parent, oldName);
        var to = Path.Combine(parent, newName);

        try
        {
            if (Directory.Exists(from)) return Directory.Exists(to) && MoveInto(from, to) ? Outcome.Merged : Outcome.BothKept;
            if (!File.Exists(to)) return Outcome.BothKept;

            if (MergeRules.TryGetValue(newName, out var rule))
            {
                if (!MergeFile(from, to, newName, rule, dataFolder)) return Outcome.BothKept;
                SetAside(from, dataFolder);
                return Outcome.Merged;
            }

            SetAside(from, dataFolder);
            return Outcome.SetAside;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Outcome.Failed;
        }
    }

    private static bool MoveInto(string from, string to)
    {
        foreach (var file in Directory.GetFiles(from))
        {
            var target = Path.Combine(to, Path.GetFileName(file));
            if (!File.Exists(target) && !Directory.Exists(target)) File.Move(file, target);
        }

        foreach (var folder in Directory.GetDirectories(from))
        {
            var target = Path.Combine(to, Path.GetFileName(folder));
            if (Directory.Exists(target)) MoveInto(folder, target);
            else if (!File.Exists(target)) Directory.Move(folder, target);
        }

        if (Directory.EnumerateFileSystemEntries(from).Any()) return false;

        Directory.Delete(from);
        return true;
    }

    private static void SetAside(string file, string dataFolder)
    {
        var folder = Path.Combine(dataFolder, BackupsFolder, SetAsideFolder);
        Directory.CreateDirectory(folder);

        var name = Path.GetFileName(file);
        var target = Path.Combine(folder, name);
        for (var n = 2; File.Exists(target); n++) target = Path.Combine(folder, $"{name}-{n}");

        File.Move(file, target);
    }

    private static bool MergeFile(string oldFile, string newFile, string name, MergeRule rule, string dataFolder)
    {
        if (name == ModLists) _ = new ModListStore(oldFile).Load();

        try
        {
            if (Parse(oldFile) is not JsonObject old || Parse(newFile) is not JsonObject current) return false;

            if (name == InstalledMods) KeepRecordsWithFiles(old, SptPathIn(dataFolder));
            Merge(old, current, rule);

            SafeFile.Write(newFile, stream => JsonSerializer.Serialize(stream, current, JsonFileOptions.Indented), keepBackups: true);
            return true;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException or FormatException)
        {
            return false;
        }
    }

    private static JsonNode? Parse(string file) => JsonNode.Parse(File.ReadAllText(file), AnyCase);

    private static void Merge(JsonObject old, JsonObject current, MergeRule rule)
    {
        foreach (var (name, value) in old.ToList())
        {
            if (value is null) continue;

            if (current[name] is not { } kept) current[name] = value.DeepClone();
            else if (value is JsonArray oldItems && kept is JsonArray items) AddMissing(oldItems, items, rule.ItemKeys);
            else if (rule.Maps.Contains(name) && value is JsonObject oldMap && kept is JsonObject map)
            {
                foreach (var (key, entry) in oldMap.ToList())
                    if (!map.ContainsKey(key)) map[key] = entry?.DeepClone();
            }
        }
    }

    private static void AddMissing(JsonArray oldItems, JsonArray items, string[] keys)
    {
        var known = items.Select(i => IdentityOf(i, keys)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = oldItems.Where(i => known.Add(IdentityOf(i, keys))).Select(i => i?.DeepClone()).ToList();
        var last = items.Select(OrderOf).Max() ?? -1;

        foreach (var item in missing.OrderBy(OrderOf))
        {
            if (OrderOf(item) is not null) item![SortOrder] = ++last;
            items.Add(item);
        }
    }

    private const string SortOrder = "SortOrder";

    private static int? OrderOf(JsonNode? item) => item is JsonObject o && o[SortOrder] is JsonValue v && v.TryGetValue<int>(out var order) ? order : null;

    private static string IdentityOf(JsonNode? item, string[] keys) =>
        item is JsonObject o && keys.Any(o.ContainsKey)
            ? string.Join('|', keys.Select(k => o[k]?.ToJsonString()))
            : item?.ToJsonString() ?? string.Empty;

    private static void KeepRecordsWithFiles(JsonObject manifest, string? sptPath)
    {
        if (manifest["Mods"] is not JsonArray records) return;

        foreach (var record in records.OfType<JsonObject>().Where(r => !HasFiles(r, sptPath)).ToList())
        {
            AppLog.Info("Paths", $"left out the old record of {record["Name"]} - none of its files are in the install");
            records.Remove(record);
        }
    }

    private static bool HasFiles(JsonObject record, string? sptPath)
    {
        var install = record["InstallPath"]?.GetValue<string>() ?? sptPath;
        if (string.IsNullOrWhiteSpace(install) || !Directory.Exists(install)) return true;

        return record["Files"] is not JsonArray { Count: > 0 } files
            || files.Any(f => f?.GetValue<string>() is { Length: > 0 } file && DisabledModPaths.OnDisk(install, file));
    }

    private static string? SptPathIn(string dataFolder)
    {
        var settings = Path.Combine(dataFolder, "settings.json");
        return File.Exists(settings) && Parse(settings) is JsonObject o ? o["SptInstallPath"]?.GetValue<string>() : null;
    }

    public static Outcome Rename(string parent, string oldName, string newName)
    {
        try
        {
            if (!Directory.Exists(parent)) return Outcome.Nothing;

            var names = new DirectoryInfo(parent).EnumerateFileSystemInfos().Select(e => e.Name).ToList();
            var hasOld = names.Contains(oldName, StringComparer.Ordinal);
            var hasNew = names.Contains(newName, StringComparer.Ordinal);

            if (!hasOld) return Outcome.Nothing;
            if (hasNew) return Outcome.BothKept;

            var from = Path.Combine(parent, oldName);
            var to = Path.Combine(parent, newName);
            if (Directory.Exists(from)) Directory.Move(from, to);
            else File.Move(from, to);
            return Outcome.Renamed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Outcome.Failed;
        }
    }

    private static void Log(Outcome outcome, string parent, string oldName, string newName)
    {
        switch (outcome)
        {
            case Outcome.Renamed:
                AppLog.Info("Paths", $"renamed {Path.Combine(parent, oldName)} to {newName}");
                break;
            case Outcome.BothKept:
                AppLog.Warn("Paths", $"left {Path.Combine(parent, oldName)} alone - {newName} already exists beside it");
                break;
            case Outcome.Merged:
                AppLog.Info("Paths", $"added what only {Path.Combine(parent, oldName)} held to {newName}");
                break;
            case Outcome.SetAside:
                AppLog.Info("Paths", $"moved {Path.Combine(parent, oldName)} to {BackupsFolder}\\{SetAsideFolder} - {newName} is newer");
                break;
            case Outcome.Failed:
                AppLog.Warn("Paths", $"couldn't rename {Path.Combine(parent, oldName)} to {newName}");
                break;
        }
    }
}
