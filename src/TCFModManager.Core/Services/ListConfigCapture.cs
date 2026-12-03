using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using TCFModManager.Core.Models;

namespace TCFModManager.Core.Services;

public enum ListConfigCaptureNoteKind
{
    NothingChanged,
    SentWhole,
    TooLarge,
    NotAllowed,
    Unreadable,
}

public sealed record ListConfigCaptureNote(string Path, ListConfigCaptureNoteKind Kind);

public sealed record CapturedConfigValue(ListConfigValue Value, bool IsPersonal, bool LooksSecret);

public sealed record CapturedConfigFile(ListConfigFile File, IReadOnlyList<CapturedConfigValue> Values, bool ContentLooksSecret)
{
    public ListConfigFile? Keep(IEnumerable<ListConfigValue> ticked)
    {
        if (File.Offer == ListConfigOffer.Whole) return File;

        var kept = ticked.Where(t => Values.Any(v => ReferenceEquals(v.Value, t))).ToList();
        if (kept.Count == 0) return null;

        return new ListConfigFile
        {
            Root = File.Root,
            Folder = File.Folder,
            Path = File.Path,
            Format = File.Format,
            Offer = File.Offer,
            ModVersion = File.ModVersion,
            Values = kept,
        };
    }

    public ListConfigFile? KeepDefaults() =>
        Keep(Values.Where(v => !v.IsPersonal && !v.LooksSecret).Select(v => v.Value));
}

public sealed record ListConfigCaptureResult(IReadOnlyList<CapturedConfigFile> Files, IReadOnlyList<ListConfigCaptureNote> Notes);

public static class ListConfigCapture
{
    public const int MaxFileBytes = 256 * 1024;

    public const int MaxListBytes = 1024 * 1024;

    private static readonly string[] AllowedExtensions = [".cfg", ".json", ".jsonc"];

    private static readonly string[] PersonalTypes = ["KeyboardShortcut", "Color"];

    private static readonly Regex SecretKey = new(
        @"token|password|passwd|secret|api[_\-]?key|auth[_\-]?key|access[_\-]?key",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex PathOrUrl = new(
        @"^\s*""?\s*([A-Za-z]:[\\/]|\\\\|/[^/]|[A-Za-z][A-Za-z0-9+.\-]*://)",
        RegexOptions.CultureInvariant);

    private static readonly Regex SecretLine = new(
        @"(token|password|passwd|secret|api[_\-]?key|auth[_\-]?key|access[_\-]?key)[^=:\r\n]*[=:]|[A-Za-z]:[\\/]|[A-Za-z][A-Za-z0-9+.\-]*://",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly JsonSerializerOptions SizeOptions = new()
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public static ListConfigCaptureResult Capture(
        string installPath,
        ModListEntry entry,
        IReadOnlyList<InstalledMod> mods,
        IReadOnlyList<ModConfigEntry> discovered,
        ListConfigOffer offer,
        ConfigBaselineStore baselines,
        IReadOnlyDictionary<string, ModConfigOptions>? options = null)
    {
        var files = new List<CapturedConfigFile>();
        var notes = new List<ListConfigCaptureNote>();

        foreach (var mod in mods.Where(m => m.Target == InstalledModTarget.Server))
            CaptureDocuments(installPath, mod, ModConfigFiles.EntryForFolder(mod.Name, options), files, notes);

        foreach (var config in discovered)
        {
            var isCfg = config.Source == ModConfigSource.Client && config.Format == ModConfigFormat.BepInExCfg;
            var isJson = config.Source == ModConfigSource.Server && config.Format == ModConfigFormat.Json;
            if (!isCfg && !isJson) continue;

            var mod = mods.FirstOrDefault(m => string.Equals(m.Name, config.ModName, StringComparison.OrdinalIgnoreCase));
            if (mod is null) continue;

            var location = isCfg
                ? (Root: ListConfigRoot.BepInExConfig, Folder: (string?)null, Path: Relative(ModConfigDiscovery.ClientConfigFolder(installPath), config.FullPath))
                : (Root: ListConfigRoot.ServerMod, Folder: System.IO.Path.GetFileName(mod.FolderPath), Path: Relative(mod.FolderPath, config.FullPath));

            if (!AllowedExtensions.Contains(System.IO.Path.GetExtension(config.FullPath), StringComparer.OrdinalIgnoreCase))
            {
                notes.Add(new ListConfigCaptureNote(config.DisplayPath, ListConfigCaptureNoteKind.NotAllowed));
                continue;
            }

            byte[] bytes;
            try
            {
                bytes = File.ReadAllBytes(config.FullPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("ListConfigs", $"couldn't read {config.DisplayPath}: {ex.Message}");
                notes.Add(new ListConfigCaptureNote(config.DisplayPath, ListConfigCaptureNoteKind.Unreadable));
                continue;
            }

            var format = isCfg ? ListConfigFormat.Cfg : ListConfigFormat.Json;
            var sendWhole = offer == ListConfigOffer.Whole;

            if (!sendWhole)
            {
                var changed = isCfg
                    ? ChangedCfgValues(TextOf(bytes))
                    : ChangedJsonValues(installPath, entry, mod, config.FullPath, bytes, baselines);

                if (changed is null)
                {
                    notes.Add(new ListConfigCaptureNote(config.DisplayPath, ListConfigCaptureNoteKind.SentWhole));
                    sendWhole = true;
                }
                else if (changed.Count == 0)
                {
                    notes.Add(new ListConfigCaptureNote(config.DisplayPath, ListConfigCaptureNoteKind.NothingChanged));
                    continue;
                }
                else
                {
                    files.Add(new CapturedConfigFile(
                        new ListConfigFile
                        {
                            Root = location.Root,
                            Folder = location.Folder,
                            Path = location.Path,
                            Format = format,
                            Offer = ListConfigOffer.Changed,
                            ModVersion = mod.Version,
                            Values = changed.Select(c => c.Value).ToList(),
                        },
                        changed,
                        false));
                    continue;
                }
            }

            if (bytes.Length > MaxFileBytes)
            {
                notes.Add(new ListConfigCaptureNote(config.DisplayPath, ListConfigCaptureNoteKind.TooLarge));
                continue;
            }

            var content = TextOf(bytes);

            files.Add(new CapturedConfigFile(
                new ListConfigFile
                {
                    Root = location.Root,
                    Folder = location.Folder,
                    Path = location.Path,
                    Format = format,
                    Offer = ListConfigOffer.Whole,
                    ModVersion = mod.Version,
                    Content = content,
                },
                [],
                SecretLine.IsMatch(content)));
        }

        return new ListConfigCaptureResult(files, notes);
    }

    private static void CaptureDocuments(
        string installPath,
        InstalledMod mod,
        ModConfigOptions? entry,
        List<CapturedConfigFile> files,
        List<ListConfigCaptureNote> notes)
    {
        foreach (var folder in entry?.UserData ?? [])
        {
            if (ModConfigPaths.Normalise(folder) is not { } clean) continue;

            var root = System.IO.Path.Combine(mod.FolderPath, clean.Replace('/', System.IO.Path.DirectorySeparatorChar));
            if (!Directory.Exists(root)) continue;

            List<string> found;
            try
            {
                found = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Take(ModConfigFiles.MaxUserDataFiles + 1).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("ListConfigs", $"couldn't read {root}: {ex.Message}");
                continue;
            }

            if (found.Count > ModConfigFiles.MaxUserDataFiles) continue;

            foreach (var full in found.Order(StringComparer.OrdinalIgnoreCase))
            {
                var display = Relative(installPath, full);

                if (!AllowedExtensions.Contains(System.IO.Path.GetExtension(full), StringComparer.OrdinalIgnoreCase))
                {
                    notes.Add(new ListConfigCaptureNote(display, ListConfigCaptureNoteKind.NotAllowed));
                    continue;
                }

                byte[] bytes;
                try
                {
                    bytes = File.ReadAllBytes(full);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    AppLog.Warn("ListConfigs", $"couldn't read {display}: {ex.Message}");
                    notes.Add(new ListConfigCaptureNote(display, ListConfigCaptureNoteKind.Unreadable));
                    continue;
                }

                if (bytes.Length > MaxFileBytes)
                {
                    notes.Add(new ListConfigCaptureNote(display, ListConfigCaptureNoteKind.TooLarge));
                    continue;
                }

                var content = TextOf(bytes);

                files.Add(new CapturedConfigFile(
                    new ListConfigFile
                    {
                        Root = ListConfigRoot.ServerMod,
                        Folder = System.IO.Path.GetFileName(mod.FolderPath),
                        Path = Relative(mod.FolderPath, full),
                        Format = string.Equals(System.IO.Path.GetExtension(full), ".cfg", StringComparison.OrdinalIgnoreCase)
                            ? ListConfigFormat.Cfg
                            : ListConfigFormat.Json,
                        Offer = ListConfigOffer.Whole,
                        ModVersion = mod.Version,
                        IsDocument = true,
                        Content = content,
                    },
                    [],
                    SecretLine.IsMatch(content)));
            }
        }
    }

    public static bool LooksSecret(string key, string value) => SecretKey.IsMatch(key) || PathOrUrl.IsMatch(value);

    public static bool ContentLooksSecret(string content) => SecretLine.IsMatch(content);

    public static int SizeOf(IEnumerable<ModListEntry> entries) =>
        JsonSerializer.SerializeToUtf8Bytes(
            entries.Where(e => e.Configs is { Count: > 0 }).Select(e => e.Configs).ToList(),
            SizeOptions).Length;

    public static bool FitsList(IEnumerable<ModListEntry> entries) => SizeOf(entries) <= MaxListBytes;

    public static bool Same(IReadOnlyList<ListConfigFile>? a, IReadOnlyList<ListConfigFile>? b)
    {
        if ((a?.Count ?? 0) == 0 && (b?.Count ?? 0) == 0) return true;
        if (a is null || b is null || a.Count != b.Count) return false;

        return string.Equals(
            JsonSerializer.Serialize(a, SizeOptions),
            JsonSerializer.Serialize(b, SizeOptions),
            StringComparison.Ordinal);
    }

    public static List<ListConfigFile> Refresh(IReadOnlyList<ListConfigFile> existing, ListConfigCaptureResult captured)
    {
        var refreshed = new List<ListConfigFile>();

        foreach (var old in existing)
        {
            var fresh = captured.Files.FirstOrDefault(f =>
                f.File.Root == old.Root
                && string.Equals(f.File.Folder, old.Folder, StringComparison.OrdinalIgnoreCase)
                && string.Equals(f.File.Path, old.Path, StringComparison.OrdinalIgnoreCase));

            if (fresh is null) continue;

            if (old.Offer == ListConfigOffer.Whole || fresh.File.Offer == ListConfigOffer.Whole)
            {
                refreshed.Add(fresh.File);
                continue;
            }

            var keys = new HashSet<string>((old.Values ?? []).Select(ListConfigListState.ValueKey), StringComparer.Ordinal);
            if (fresh.Keep(fresh.Values.Where(v => keys.Contains(ListConfigListState.ValueKey(v.Value))).Select(v => v.Value)) is { } kept)
                refreshed.Add(kept);
        }

        return refreshed;
    }

    public static ListConfigOffer OfferOf(IReadOnlyList<ListConfigFile>? configs) =>
        configs?.Where(f => !f.IsDocument).ToList() is { Count: > 0 } settings && settings.All(f => f.Offer == ListConfigOffer.Whole)
            ? ListConfigOffer.Whole
            : ListConfigOffer.Changed;

    private static List<CapturedConfigValue> ChangedCfgValues(string text) =>
        BepInExConfigFile.Parse(text).Settings
            .Where(s => s.HasDefault && s.DiffersFromDefault)
            .Select(s => new CapturedConfigValue(
                new ListConfigValue { Section = s.Section, Key = s.Key, Value = s.Value },
                PersonalTypes.Contains(s.SettingType ?? string.Empty, StringComparer.OrdinalIgnoreCase),
                SecretKey.IsMatch(s.Key) || PathOrUrl.IsMatch(s.Value)))
            .ToList();

    private static List<CapturedConfigValue>? ChangedJsonValues(
        string installPath,
        ModListEntry entry,
        InstalledMod mod,
        string fullPath,
        byte[] current,
        ConfigBaselineStore baselines)
    {
        if (entry.ModId is not { } modId) return null;

        var baselinePath = baselines.Find(modId, entry.IsAddon, mod.Version, Relative(installPath, fullPath));
        if (baselinePath is null) return null;

        byte[] baseline;
        try
        {
            baseline = File.ReadAllBytes(baselinePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("ListConfigs", $"couldn't read the shipped copy of {fullPath}: {ex.Message}");
            return null;
        }

        return JsonConfigMerge.ChangedValues(baseline, current)?
            .Select(c => new CapturedConfigValue(
                new ListConfigValue { Key = c.Key, Value = c.Value },
                false,
                SecretKey.IsMatch(c.Key) || PathOrUrl.IsMatch(c.Value)))
            .ToList();
    }

    private static string Relative(string root, string fullPath) =>
        System.IO.Path.GetRelativePath(root, fullPath).Replace('\\', '/');

    private static string TextOf(byte[] bytes)
    {
        var start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        return Encoding.UTF8.GetString(bytes, start, bytes.Length - start);
    }
}
