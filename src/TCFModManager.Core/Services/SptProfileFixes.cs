using System.Text.Json;
using System.Text.RegularExpressions;

namespace TCFModManager.Core.Services;

public enum SptProfileFixState
{
    NotFound,
    Off,
    On,
}

public enum SptProfileFixKind
{
    None,
    RemoveModItemsAndTraders,
    PurgeDisabledModdedContent,
}

public enum SptProfileFixOutcome
{
    TurnedOn,
    NotChangeable,
    Failed,
}

//
// OPEN-52 N29: SPT's own fix for a profile it won't load - core.json's removeModItemsFromProfile and
// removeInvalidTradersFromProfile, or purgeDisabledModdedContent where core.json has it (SPT 5.0)
// (OPEN-95). Only those values are changed; the file as it was is kept beside it the first time.
//
public static partial class SptProfileFixes
{
    public static readonly string[] Switches = ["removeModItemsFromProfile", "removeInvalidTradersFromProfile"];

    public const string PurgeSwitch = "purgeDisabledModdedContent";

    public const string BackupSuffix = ".before-tcfmm";

    [GeneratedRegex(@"(""(?<name>removeModItemsFromProfile|removeInvalidTradersFromProfile|purgeDisabledModdedContent)""\s*:\s*)(?<value>true|false)")]
    private static partial Regex Switch();

    // SPT 4 keeps core.json in SPT_Data/configs, SPT 3 in SPT_Data/Server/configs.
    public static string? ConfigPath(string? installPath)
    {
        if (string.IsNullOrWhiteSpace(installPath)
            || !SptInstallationService.TryGetServerRoot(installPath, out var serverRoot)) return null;

        var server = Path.Combine(installPath, serverRoot);
        return new[]
            {
                Path.Combine(server, "SPT_Data", "configs", "core.json"),
                Path.Combine(server, "SPT_Data", "Server", "configs", "core.json"),
            }
            .FirstOrDefault(File.Exists);
    }

    public static SptProfileFixState Read(string? configPath) =>
        ReadText(configPath) is { } json ? StateOf(json) : SptProfileFixState.NotFound;

    public static bool ReadStripsOnStart(string? configPath) =>
        ReadText(configPath) is { } json && StripsOnStart(json);

    public static bool StripsOnStart(string json)
    {
        var values = Values(json);
        return Switches.Any(s => values.TryGetValue(s, out var on) && on);
    }

    public static SptProfileFixKind ReadKind(string? configPath) =>
        ReadText(configPath) is { } json ? KindOf(json) : SptProfileFixKind.None;

    public static SptProfileFixKind KindOf(string json) => KindOf(Values(json));

    public static IReadOnlyList<string> SwitchesFor(SptProfileFixKind kind) => kind switch
    {
        SptProfileFixKind.PurgeDisabledModdedContent => [PurgeSwitch],
        SptProfileFixKind.RemoveModItemsAndTraders => Switches,
        _ => [],
    };

    public static SptProfileFixState StateOf(string json)
    {
        var values = Values(json);
        var wanted = SwitchesFor(KindOf(values));

        if (wanted.Count == 0) return SptProfileFixState.NotFound;
        return wanted.All(s => values[s]) ? SptProfileFixState.On : SptProfileFixState.Off;
    }

    public static string? TurnedOn(string json)
    {
        var wanted = SwitchesFor(KindOf(json));
        if (wanted.Count == 0) return null;

        var changed = Switch().Replace(json,
            m => wanted.Contains(m.Groups["name"].Value) ? m.Groups[1].Value + "true" : m.Value);
        try
        {
            using var _ = JsonDocument.Parse(changed,
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (JsonException)
        {
            return null;
        }

        return changed;
    }

    public static SptProfileFixOutcome TurnOn(string configPath)
    {
        try
        {
            var json = File.ReadAllText(configPath);
            if (TurnedOn(json) is not { } changed) return SptProfileFixOutcome.NotChangeable;

            var backup = configPath + BackupSuffix;
            if (!File.Exists(backup)) File.Copy(configPath, backup);

            SafeFile.WriteText(configPath, changed);
            AppLog.Info("Diagnose", $"turned on {string.Join(", ", SwitchesFor(KindOf(json)))} in {configPath}");
            return SptProfileFixOutcome.TurnedOn;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("Diagnose", $"couldn't change {configPath}: {ex.Message}");
            return SptProfileFixOutcome.Failed;
        }
    }

    private static string? ReadText(string? configPath)
    {
        if (configPath is null || !File.Exists(configPath)) return null;

        try
        {
            return File.ReadAllText(configPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Debug("Diagnose", $"couldn't read {configPath}: {ex.Message}");
            return null;
        }
    }

    private static Dictionary<string, bool> Values(string json) =>
        Switch().Matches(json)
            .GroupBy(m => m.Groups["name"].Value)
            .ToDictionary(g => g.Key, g => g.All(m => m.Groups["value"].Value == "true"));

    private static SptProfileFixKind KindOf(Dictionary<string, bool> values) =>
        values.ContainsKey(PurgeSwitch) ? SptProfileFixKind.PurgeDisabledModdedContent
        : Switches.All(values.ContainsKey) ? SptProfileFixKind.RemoveModItemsAndTraders
        : SptProfileFixKind.None;
}
