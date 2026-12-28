using System.Text;
using TCFModManager.Core.Models;

namespace TCFModManager.Core.Services;

public enum ListConfigNoteKind
{
    NotForThisMachine,
    Held,
    NotTaking,
    WaitsForInstall,
    Refused,
    Unreadable,
    NoFileToMerge,
    VersionDrift,
    NoDefaults,
    KeysMissing,
    DocumentKept,
}

public sealed record ListConfigNote(string ModKey, string Path, ListConfigNoteKind Kind, IReadOnlyList<string>? Keys = null);

public sealed record ListConfigFileAction(
    ListConfigFile Source,
    string ModKey,
    string FullPath,
    ListConfigTake Take,
    string NewText,
    bool Creates,
    bool Changes,
    IReadOnlyDictionary<string, string> Applied,
    IReadOnlyDictionary<string, string> KeptUsers);

public sealed record ListConfigPlan(IReadOnlyList<ListConfigFileAction> Actions, IReadOnlyList<ListConfigNote> Notes)
{
    public int HeldCount => Notes.Count(n => n.Kind == ListConfigNoteKind.Held);

    public IEnumerable<ListConfigFileAction> Writes => Actions.Where(a => a.Changes);
}

public enum ListConfigWriteFailure
{
    OriginalNotKept,
    WriteFailed,
}

public sealed record ListConfigApplyResult(
    IReadOnlyList<ListConfigFileAction> Written,
    IReadOnlyList<(ListConfigFileAction Action, ListConfigWriteFailure Failure)> Failed);

public sealed record ListConfigRestoreResult(IReadOnlyList<string> Restored, IReadOnlyList<string> Failed)
{
    // Where the files as they were went, for the ones that changed.
    public IReadOnlyList<string> Copies { get; init; } = [];
}

public static class ListConfigApplier
{
    private static readonly string[] AllowedExtensions = [".cfg", ".json", ".jsonc"];

    public static ListConfigPlan Plan(
        string installPath,
        ModList list,
        ListConfigListState state,
        ModListEntryScope machine,
        IReadOnlyList<InstalledMod> installed,
        ConfigBaselineStore baselines)
    {
        var actions = new List<ListConfigFileAction>();
        var notes = new List<ListConfigNote>();

        foreach (var entry in list.Entries)
        {
            if (entry.Configs is not { Count: > 0 } configs) continue;

            var modKey = ListConfigListState.ModKeyFor(entry);

            foreach (var file in configs)
            {
                if (!machine.HasFlag(ModListEntryScope.Client))
                {
                    notes.Add(new ListConfigNote(modKey, file.Path, ListConfigNoteKind.NotForThisMachine));
                    continue;
                }

                var reaches = ModList.ScopeApplies(entry.EffectiveScope, machine);

                if (!reaches)
                {
                    var serverOnly = entry.EffectiveScope.HasFlag(ModListEntryScope.Server) && file.Root == ListConfigRoot.ServerMod;
                    notes.Add(new ListConfigNote(modKey, file.Path, serverOnly ? ListConfigNoteKind.Held : ListConfigNoteKind.NotForThisMachine));
                    continue;
                }

                if (!state.IsTakingFor(modKey))
                {
                    notes.Add(new ListConfigNote(modKey, file.Path, ListConfigNoteKind.NotTaking));
                    continue;
                }

                var located = Locate(installPath, entry, file, installed);
                if (located.Outcome != LocateOutcome.Found)
                {
                    notes.Add(new ListConfigNote(modKey, file.Path,
                        located.Outcome == LocateOutcome.Refused ? ListConfigNoteKind.Refused : ListConfigNoteKind.WaitsForInstall));
                    continue;
                }

                var action = PlanFile(installPath, entry, file, modKey, state, located, baselines, notes);
                if (action is not null) actions.Add(action);
            }
        }

        return new ListConfigPlan(actions, notes);
    }

    public static ListConfigApplyResult Apply(
        string installPath,
        ListConfigPlan plan,
        ListConfigListState state,
        string originalsDirectory,
        DateTimeOffset timestamp)
    {
        var written = new List<ListConfigFileAction>();
        var failed = new List<(ListConfigFileAction, ListConfigWriteFailure)>();

        foreach (var action in plan.Actions)
        {
            var fileState = state.FileFor(action.Source);
            if (fileState is null)
            {
                fileState = new ListConfigFileState
                {
                    Root = action.Source.Root,
                    Folder = action.Source.Folder,
                    Path = action.Source.Path,
                    ModKey = action.ModKey,
                };
                state.Files.Add(fileState);
            }

            fileState.Target ??= Path.GetRelativePath(installPath, action.FullPath).Replace('\\', '/');

            if (action.Changes)
            {
                if (!KeepOriginal(installPath, action.FullPath, fileState, originalsDirectory)
                    || !ModConfigStore.TryBackup(installPath, action.FullPath, timestamp, out _, out _))
                {
                    failed.Add((action, ListConfigWriteFailure.OriginalNotKept));
                    continue;
                }

                try
                {
                    var directory = Path.GetDirectoryName(action.FullPath);
                    if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                    SafeFile.WriteBytes(action.FullPath, Encode(action.FullPath, action.NewText));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    AppLog.Warn("ListConfigs", $"couldn't write {action.FullPath}: {ex.Message}");
                    failed.Add((action, ListConfigWriteFailure.WriteFailed));
                    continue;
                }

                written.Add(action);
            }

            foreach (var (key, value) in action.Applied) fileState.LastApplied[key] = value;
        }

        return new ListConfigApplyResult(written, failed);
    }

    public static void UseListsValues(ListConfigPlan plan, ListConfigListState state, string modKey)
    {
        foreach (var action in plan.Actions.Where(a =>
                     a.KeptUsers.Count > 0 && string.Equals(a.ModKey, modKey, StringComparison.OrdinalIgnoreCase)))
        {
            if (state.FileFor(action.Source) is not { } file) continue;
            foreach (var (key, value) in action.KeptUsers) file.LastApplied[key] = value;
        }
    }

    public static ListConfigRestoreResult RestoreOriginals(
        string installPath,
        ListConfigListState state,
        string originalsDirectory,
        DateTimeOffset timestamp,
        IReadOnlyCollection<string>? modKeys = null)
    {
        var restored = new List<string>();
        var failed = new List<string>();
        var copies = new List<string>();

        foreach (var file in state.Files.ToList())
        {
            if (modKeys is not null && !modKeys.Contains(file.ModKey, StringComparer.OrdinalIgnoreCase)) continue;

            if (file.Target is null || ModConfigPaths.Normalise(file.Target) is not { } clean || clean.Contains(':'))
            {
                state.Files.Remove(file);
                continue;
            }

            var target = Path.Combine(installPath, clean.Replace('/', Path.DirectorySeparatorChar));

            try
            {
                byte[]? before = null;
                if (file.Original is { } original && !file.HadNoOriginal)
                {
                    var source = Path.Combine(originalsDirectory, original.Replace('/', Path.DirectorySeparatorChar));
                    if (!File.Exists(source))
                    {
                        failed.Add(clean);
                        continue;
                    }

                    before = File.ReadAllBytes(source);
                }

                var changes = before is null
                    ? file.HadNoOriginal && File.Exists(target)
                    : !File.Exists(target) || !File.ReadAllBytes(target).AsSpan().SequenceEqual(before);

                if (changes)
                {
                    if (!Directory.Exists(Path.GetDirectoryName(target))
                        || !ModConfigStore.TryBackup(installPath, target, timestamp, out var copy, out _))
                    {
                        AppLog.Warn("ListConfigs", $"left {clean} as it is: its folder is gone or it couldn't be copied first");
                        failed.Add(clean);
                        continue;
                    }

                    if (copy is not null) copies.Add(copy);

                    if (before is null) File.Delete(target);
                    else SafeFile.WriteBytes(target, before);
                }

                restored.Add(clean);
                state.Files.Remove(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("ListConfigs", $"couldn't put back {clean}: {ex.Message}");
                failed.Add(clean);
            }
        }

        if (modKeys is null)
        {
            state.Taking = false;
        }
        else
        {
            foreach (var key in modKeys)
                if (!state.NotTakingForMods.Contains(key, StringComparer.OrdinalIgnoreCase)) state.NotTakingForMods.Add(key);
        }

        return new ListConfigRestoreResult(restored, failed) { Copies = copies };
    }

    private enum LocateOutcome
    {
        Found,
        Refused,
        NotInstalled,
    }

    private sealed record Located(string FullPath, InstalledMod? Mod, LocateOutcome Outcome);

    private static Located Locate(string installPath, ModListEntry entry, ListConfigFile file, IReadOnlyList<InstalledMod> installed)
    {
        if (ModConfigPaths.Normalise(file.Path) is not { } clean
            || clean.Contains(':')
            || !AllowedExtensions.Contains(Path.GetExtension(clean), StringComparer.OrdinalIgnoreCase)
            || (file.Root != ListConfigRoot.BepInExConfig && (file.Folder is null || !IsSingleSegment(file.Folder))))
        {
            return new Located(string.Empty, null, LocateOutcome.Refused);
        }

        var native = clean.Replace('/', Path.DirectorySeparatorChar);
        var names = new HashSet<string>(entry.Folders, StringComparer.OrdinalIgnoreCase);

        var mod = file.Root switch
        {
            ListConfigRoot.ServerMod => installed.FirstOrDefault(m =>
                m.Target == InstalledModTarget.Server && string.Equals(m.Name, file.Folder, StringComparison.OrdinalIgnoreCase)),
            ListConfigRoot.Plugin => installed.FirstOrDefault(m =>
                m.Target == InstalledModTarget.Client && string.Equals(m.Name, file.Folder, StringComparison.OrdinalIgnoreCase)),
            _ => installed.FirstOrDefault(m => m.Target == InstalledModTarget.Client && names.Contains(m.Name)),
        };

        if (mod is null) return new Located(string.Empty, null, LocateOutcome.NotInstalled);

        var target = file.Root == ListConfigRoot.BepInExConfig
            ? Path.Combine(ModConfigDiscovery.ClientConfigFolder(installPath), native)
            : Path.Combine(mod.FolderPath, native);

        if (ProtectedInstallPaths.IsProtected(Path.GetRelativePath(installPath, target))) return new Located(string.Empty, null, LocateOutcome.Refused);

        return new Located(target, mod, LocateOutcome.Found);
    }

    private static ListConfigFileAction? PlanFile(
        string installPath,
        ModListEntry entry,
        ListConfigFile file,
        string modKey,
        ListConfigListState state,
        Located located,
        ConfigBaselineStore baselines,
        List<ListConfigNote> notes)
    {
        var take = state.TakeFor(modKey);
        var isCfg = file.Format == ListConfigFormat.Cfg;

        if (take == ListConfigTake.Whole
            && file.ModVersion is { } captured
            && located.Mod?.Version is { } installedVersion
            && !string.Equals(captured, installedVersion, StringComparison.OrdinalIgnoreCase))
        {
            notes.Add(new ListConfigNote(modKey, file.Path, ListConfigNoteKind.VersionDrift));
            take = ListConfigTake.Merge;
        }

        byte[]? current = null;
        if (File.Exists(located.FullPath))
        {
            try
            {
                current = File.ReadAllBytes(located.FullPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("ListConfigs", $"couldn't read {located.FullPath}: {ex.Message}");
                notes.Add(new ListConfigNote(modKey, file.Path, ListConfigNoteKind.Unreadable));
                return null;
            }
        }

        var hostValues = file.Offer == ListConfigOffer.Changed
            ? (file.Values ?? [])
                .GroupBy(ListConfigListState.ValueKey, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Last().Value, StringComparer.Ordinal)
            : ValuesOf(isCfg, file.Content ?? string.Empty);

        var fileState = state.FileFor(file);
        var kept = new Dictionary<string, string>(StringComparer.Ordinal);
        var none = new Dictionary<string, string>(StringComparer.Ordinal);

        if (file.IsDocument)
        {
            if (current is not null && take == ListConfigTake.Merge)
            {
                notes.Add(new ListConfigNote(modKey, file.Path, ListConfigNoteKind.DocumentKept));
                return null;
            }

            return Action(file, modKey, located, take, file.Content ?? string.Empty, current, none, kept);
        }

        if (file.Offer == ListConfigOffer.Whole && (take == ListConfigTake.Whole || current is null))
            return Action(file, modKey, located, take, file.Content ?? string.Empty, current, hostValues ?? none, kept);

        if (current is null)
        {
            notes.Add(new ListConfigNote(modKey, file.Path, ListConfigNoteKind.NoFileToMerge));
            return null;
        }

        if (file.Offer == ListConfigOffer.Whole)
            hostValues = HostChanges(isCfg, file.Content ?? string.Empty, isCfg ? null : Defaults(installPath, entry, file, located, current, baselines));

        if (hostValues is null)
        {
            notes.Add(new ListConfigNote(modKey, file.Path, ListConfigNoteKind.Unreadable));
            return null;
        }

        byte[] startFrom = current;

        if (take == ListConfigTake.Whole)
        {
            var defaults = Defaults(installPath, entry, file, located, current, baselines);
            if (defaults is null)
            {
                notes.Add(new ListConfigNote(modKey, file.Path, ListConfigNoteKind.NoDefaults));
                take = ListConfigTake.Merge;
            }
            else
            {
                startFrom = defaults;
            }
        }

        var toSet = new Dictionary<string, string>(StringComparer.Ordinal);

        if (take == ListConfigTake.Merge)
        {
            var currentValues = ValuesOf(isCfg, TextOf(current));

            foreach (var (key, value) in hostValues)
            {
                var userValue = currentValues?.GetValueOrDefault(key);

                if (fileState is not null
                    && fileState.LastApplied.TryGetValue(key, out var last)
                    && userValue is not null
                    && !string.Equals(userValue, last, StringComparison.Ordinal)
                    && !string.Equals(userValue, value, StringComparison.Ordinal))
                {
                    kept[key] = userValue;
                    continue;
                }

                toSet[key] = value;
            }
        }
        else
        {
            foreach (var (key, value) in hostValues) toSet[key] = value;
        }

        var (text, missing) = isCfg ? SetCfg(TextOf(startFrom), toSet) : SetJson(startFrom, toSet);

        if (text is null)
        {
            notes.Add(new ListConfigNote(modKey, file.Path, ListConfigNoteKind.Unreadable));
            return null;
        }

        if (missing.Count > 0)
        {
            notes.Add(new ListConfigNote(modKey, file.Path, ListConfigNoteKind.KeysMissing, missing));
            foreach (var key in missing) toSet.Remove(key);
        }

        return Action(file, modKey, located, take, text, current, toSet, kept);
    }

    private static ListConfigFileAction Action(
        ListConfigFile file,
        string modKey,
        Located located,
        ListConfigTake take,
        string text,
        byte[]? current,
        IReadOnlyDictionary<string, string> applied,
        IReadOnlyDictionary<string, string> kept) =>
        new(file, modKey, located.FullPath, take, text,
            Creates: current is null,
            Changes: current is null || !string.Equals(TextOf(current), text, StringComparison.Ordinal),
            applied,
            kept);

    private static byte[]? Defaults(
        string installPath,
        ModListEntry entry,
        ListConfigFile file,
        Located located,
        byte[] current,
        ConfigBaselineStore baselines)
    {
        if (file.Format == ListConfigFormat.Cfg)
        {
            var parsed = BepInExConfigFile.Parse(TextOf(current));
            parsed.ResetAllToDefault();
            return Encoding.UTF8.GetBytes(parsed.ToText());
        }

        if (entry.ModId is not { } modId || located.Mod is null) return null;

        var relative = Path.GetRelativePath(installPath, located.FullPath).Replace('\\', '/');
        if (baselines.Find(modId, entry.IsAddon, located.Mod.Version, relative) is not { } baseline) return null;

        try
        {
            return File.ReadAllBytes(baseline);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("ListConfigs", $"couldn't read the shipped copy of {relative}: {ex.Message}");
            return null;
        }
    }

    private static Dictionary<string, string>? HostChanges(bool isCfg, string content, byte[]? jsonDefaults)
    {
        if (isCfg)
        {
            return ListConfigCapture.ChangedCfgValues(content)
                .Where(v => !v.IsPersonal && !v.LooksSecret)
                .GroupBy(v => ListConfigListState.ValueKey(v.Value))
                .ToDictionary(g => g.Key, g => g.Last().Value.Value, StringComparer.Ordinal);
        }

        var host = Encoding.UTF8.GetBytes(content);
        var changed = jsonDefaults is null ? JsonConfigMerge.Values(host) : JsonConfigMerge.ChangedValues(jsonDefaults, host);

        return changed?
            .Where(c => !ListConfigCapture.LooksSecret(c.Key, c.Value))
            .ToDictionary(c => c.Key, c => c.Value, StringComparer.Ordinal);
    }

    private static Dictionary<string, string>? ValuesOf(bool isCfg, string text) =>
        isCfg
            ? BepInExConfigFile.Parse(text).Settings
                .GroupBy(s => ListConfigListState.ValueKey(new ListConfigValue { Section = s.Section, Key = s.Key, Value = s.Value }))
                .ToDictionary(g => g.Key, g => g.Last().Value, StringComparer.Ordinal)
            : JsonConfigMerge.Values(Encoding.UTF8.GetBytes(text));

    private static (string? Text, List<string> Missing) SetCfg(string text, IReadOnlyDictionary<string, string> values)
    {
        var parsed = BepInExConfigFile.Parse(text);
        var missing = new List<string>();

        foreach (var (key, value) in values)
        {
            var setting = parsed.Settings.LastOrDefault(s =>
                string.Equals(ListConfigListState.ValueKey(new ListConfigValue { Section = s.Section, Key = s.Key, Value = s.Value }), key, StringComparison.Ordinal));

            if (setting is null)
            {
                missing.Add(key);
                continue;
            }

            setting.Value = value;
        }

        return (parsed.ToText(), missing);
    }

    private static (string? Text, List<string> Missing) SetJson(byte[] current, IReadOnlyDictionary<string, string> values) =>
        JsonConfigMerge.SetValues(current, values) is { } result
            ? (TextOf(result.Content), result.Missing)
            : (null, []);

    private static bool KeepOriginal(string installPath, string fullPath, ListConfigFileState state, string originalsDirectory)
    {
        if (state.Original is not null || state.HadNoOriginal) return true;

        if (!File.Exists(fullPath))
        {
            state.HadNoOriginal = true;
            return true;
        }

        var relative = Path.GetRelativePath(installPath, fullPath).Replace('\\', '/');
        var destination = Path.Combine(originalsDirectory, relative.Replace('/', Path.DirectorySeparatorChar));

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(fullPath, destination, overwrite: true);
            state.Original = relative;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("ListConfigs", $"couldn't keep the original of {relative}: {ex.Message}");
            return false;
        }
    }

    private static bool IsSingleSegment(string folder) =>
        ModConfigPaths.Normalise(folder) is { } clean && !clean.Contains('/') && !clean.Contains(':');

    private static byte[] Encode(string fullPath, string text)
    {
        var bom = false;
        try
        {
            if (File.Exists(fullPath))
            {
                using var stream = File.OpenRead(fullPath);
                var head = new byte[3];
                bom = stream.Read(head, 0, 3) == 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        var body = Encoding.UTF8.GetBytes(text);
        return bom ? [0xEF, 0xBB, 0xBF, .. body] : body;
    }

    private static string TextOf(byte[] bytes)
    {
        var start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        return Encoding.UTF8.GetString(bytes, start, bytes.Length - start);
    }
}
