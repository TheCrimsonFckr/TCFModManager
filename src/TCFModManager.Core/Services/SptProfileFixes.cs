using System.Text.RegularExpressions;

namespace TCFModManager.Core.Services;

public enum SptProfileFixKind
{
    None,
    RemoveModItemsAndTraders,
    PurgeDisabledModdedContent,
}

//
// SPT's own clean-up settings in core.json: removeModItemsFromProfile and removeInvalidTradersFromProfile
// on SPT 4.0 and 4.1, purgeDisabledModdedContent on SPT 5.0. Read only.
//
public static partial class SptProfileFixes
{
    public static readonly string[] Switches = ["removeModItemsFromProfile", "removeInvalidTradersFromProfile"];

    public const string PurgeSwitch = "purgeDisabledModdedContent";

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
