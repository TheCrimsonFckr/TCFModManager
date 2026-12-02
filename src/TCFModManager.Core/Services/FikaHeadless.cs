using System.Text.Json;

namespace TCFModManager.Core.Services;

//
// OPEN-81 Q7: whether this machine's Fika headless is hosting a raid, from the server's
// /fika/headless/get (SptLauncherApi.FikaHeadlessesAsync). Checked live 2026-12-02 against Fika 2.4.6:
// the list is keyed by the headless profile id, and State is EHeadlessStatus as a number.
//
public static class FikaHeadless
{
    public const int Ready = 1;
    public const int InRaid = 2;

    public const string ConfigFileName = "HeadlessConfig.json";

    //
    // The headless profile id from HeadlessConfig.json in the headless install's root - the folder
    // FikaHeadlessManager.exe runs from. Null when the file is missing, unreadable or has none.
    //
    public static string? ReadProfileId(string? headlessRoot)
    {
        if (string.IsNullOrWhiteSpace(headlessRoot)) return null;

        var path = Path.Combine(headlessRoot, ConfigFileName);
        if (!File.Exists(path)) return null;

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });

            if (document.RootElement.ValueKind != JsonValueKind.Object) return null;

            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (string.Equals(property.Name, "ProfileId", StringComparison.OrdinalIgnoreCase)
                    && property.Value.ValueKind == JsonValueKind.String
                    && property.Value.GetString() is { Length: > 0 } id)
                {
                    return id.Trim();
                }
            }

            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            AppLog.Warn("Launch", $"couldn't read {path}: {ex.Message}");
            return null;
        }
    }

    //
    // This headless's own entry when it is listed. Otherwise the only headless on the server, and with
    // several, any of them in a raid - a restart waits rather than guess which one is this machine.
    // Not listed at all means not connected, so not in a raid.
    //
    public static bool IsInRaid(IReadOnlyDictionary<string, int> headlesses, string? profileId)
    {
        if (profileId is not null && headlesses.TryGetValue(profileId, out var own)) return own == InRaid;
        if (headlesses.Count == 1) return headlesses.Values.Single() == InRaid;
        return headlesses.Values.Any(state => state == InRaid);
    }
}
