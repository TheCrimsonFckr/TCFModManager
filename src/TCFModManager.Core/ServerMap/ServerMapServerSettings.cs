using System.Text.Json;
using System.Text.Json.Nodes;
using TCFModManager.Core.Services;

namespace TCFModManager.Core.ServerMap;

//
// The server operator's settings, in Data\ServerMap\servermap.json beside the key - the file the
// Server Map mod re-reads on every change. Only ever touched on the machine running the server,
// which is the one where the key file is found.
//
// Written as a merge into whatever is already there, so a setting a later mod version adds, or one
// the operator typed by hand, survives the app switching another one.
//
// In a file that can't be read every switch counts as on, here as on the server (HostSettings).
//
public static class ServerMapServerSettings
{
    public const string FileName = "servermap.json";

    public const string LanOnlyProperty = "lanOnly";

    public const string HideOtherProfilesProperty = "hideOtherProfiles";

    public const string ProtectOtherProfilesProperty = "protectOtherProfiles";

    private static readonly string[] Switches = [LanOnlyProperty, HideOtherProfilesProperty, ProtectOtherProfilesProperty];

    // Null when this machine runs no Server Map server.
    public static string? PathFor(string? sptInstallPath, string? appDirectory = null) =>
        ServerMapKeyFile.TryFind(sptInstallPath, out var key, appDirectory)
            ? Path.Combine(Path.GetDirectoryName(key)!, FileName)
            : null;

    public static bool ReadLanOnly(string path) => ReadSwitch(path, LanOnlyProperty);

    public static bool TryWriteLanOnly(string path, bool lanOnly) => TryWriteSwitch(path, LanOnlyProperty, lanOnly);

    public static bool ReadSwitch(string path, string property)
    {
        try
        {
            if (!File.Exists(path)) return false;

            var root = Parse(File.ReadAllText(path), out var readable);
            return !readable || Find(root, property) is { } value && value.GetValue<bool>();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    // Not readable when it isn't an object, or when one of the switches in it isn't true or false.
    private static JsonObject Parse(string text, out bool readable)
    {
        try
        {
            if (JsonNode.Parse(text) is JsonObject root)
            {
                readable = Switches.All(s => !Has(root, s) || Find(root, s)?.GetValueKind() is JsonValueKind.True or JsonValueKind.False);
                return root;
            }
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
        }

        readable = false;
        return [];
    }

    private static bool Has(JsonObject root, string property) =>
        root.Any(p => string.Equals(p.Key, property, StringComparison.OrdinalIgnoreCase));

    private static JsonNode? Find(JsonObject root, string property) =>
        root.LastOrDefault(p => string.Equals(p.Key, property, StringComparison.OrdinalIgnoreCase)).Value;

    private static void Set(JsonObject root, string property, bool on)
    {
        foreach (var key in root.Select(p => p.Key).Where(k => string.Equals(k, property, StringComparison.OrdinalIgnoreCase)).ToList())
            root.Remove(key);

        root[property] = on;
    }

    public static bool TryWriteSwitch(string path, string property, bool on)
    {
        try
        {
            var root = new JsonObject();
            if (File.Exists(path))
            {
                root = Parse(File.ReadAllText(path), out var readable);

                // A hand edit that broke the file is replaced rather than left blocking the switch.
                if (!readable)
                {
                    foreach (var other in Switches) Set(root, other, true);
                }
            }

            Set(root, property, on);

            var temp = path + ".tmp";
            File.WriteAllText(temp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, path, overwrite: true);

            AppLog.Info("ServerMap", $"{property} switched {(on ? "on" : "off")}");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("ServerMap", $"couldn't write {path}: {ex.Message}");
            return false;
        }
    }
}
