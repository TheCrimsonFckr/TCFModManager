using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using TCFModManager.Core.Models;

namespace TCFModManager.Core.Services;

public enum ListConfigCaptureNoteKind
{
    TooLarge,
    NotAllowed,
    Unreadable,
}

public sealed record ListConfigCaptureNote(string Path, ListConfigCaptureNoteKind Kind);

public sealed record CapturedConfigValue(ListConfigValue Value, bool IsPersonal, bool LooksSecret);

public sealed record CapturedConfigFile(ListConfigFile File, bool ContentLooksSecret);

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
        IReadOnlyList<InstalledMod> mods,
        IReadOnlyList<ModConfigEntry> discovered,
        IReadOnlyDictionary<string, ModConfigOptions>? options = null)
    {
        var files = new List<CapturedConfigFile>();
        var notes = new List<ListConfigCaptureNote>();

        foreach (var mod in mods.Where(m => m.Target == InstalledModTarget.Server))
            CaptureDocuments(installPath, mod, ModConfigFiles.EntryForFolder(mod.Name, options), files, notes);

        foreach (var config in discovered)
        {
            if (!IsCarried(config)) continue;
            var isCfg = config.Source == ModConfigSource.Client;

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
                    SecretLine.IsMatch(content)));
            }
        }
    }

    public static bool HasAny(
        IReadOnlyList<InstalledMod> mods,
        IReadOnlyList<ModConfigEntry> discovered,
        IReadOnlyDictionary<string, ModConfigOptions>? options = null) =>
        discovered.Any(c => IsCarried(c) && mods.Any(m => string.Equals(m.Name, c.ModName, StringComparison.OrdinalIgnoreCase)))
        || mods.Any(m => m.Target == InstalledModTarget.Server
            && (ModConfigFiles.EntryForFolder(m.Name, options)?.UserData ?? []).Any(folder =>
                ModConfigPaths.Normalise(folder) is { } clean
                && Directory.Exists(System.IO.Path.Combine(m.FolderPath, clean.Replace('/', System.IO.Path.DirectorySeparatorChar)))));

    private static bool IsCarried(ModConfigEntry config) =>
        (config.Source == ModConfigSource.Client && config.Format == ModConfigFormat.BepInExCfg)
        || (config.Source == ModConfigSource.Server && config.Format == ModConfigFormat.Json);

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

            if (fresh is not null) refreshed.Add(fresh.File);
        }

        return refreshed;
    }

    internal static List<CapturedConfigValue> ChangedCfgValues(string text) =>
        BepInExConfigFile.Parse(text).Settings
            .Where(s => s.HasDefault && s.DiffersFromDefault)
            .Select(s => new CapturedConfigValue(
                new ListConfigValue { Section = s.Section, Key = s.Key, Value = s.Value },
                PersonalTypes.Contains(s.SettingType ?? string.Empty, StringComparer.OrdinalIgnoreCase),
                SecretKey.IsMatch(s.Key) || PathOrUrl.IsMatch(s.Value)))
            .ToList();

    private static string Relative(string root, string fullPath) =>
        System.IO.Path.GetRelativePath(root, fullPath).Replace('\\', '/');

    private static string TextOf(byte[] bytes)
    {
        var start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        return Encoding.UTF8.GetString(bytes, start, bytes.Length - start);
    }
}
