using System.Text.Json;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;

namespace TCFModManager.Core.ServerMap;

// Which mod list each profile on this machine's server plays with, by name: data\ServerMap\
// profile-playlists.json, written here and read by the Server Map mod for /profiles.
public static class ServerMapProfilePlaylists
{
    public const string FileName = "profile-playlists.json";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private static readonly object Gate = new();

    public static IReadOnlyDictionary<string, string> From(ModListData data)
    {
        var names = data.Lists.GroupBy(l => l.Id).ToDictionary(g => g.Key, g => g.First().Name);
        var playlists = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var link in data.ProfileLinks)
            if (names.TryGetValue(link.ListId, out var name) && !string.IsNullOrWhiteSpace(name)) playlists[link.ProfileId] = name;

        return playlists;
    }

    // Written only when it differs from the file; no file is made to say there are none.
    public static bool TryPublish(string directory, IReadOnlyDictionary<string, string> playlists)
    {
        var path = Path.Combine(directory, FileName);
        try
        {
            var text = JsonSerializer.Serialize(new { schemaVersion = 1, playlists }, Json);

            lock (Gate)
            {
                var exists = File.Exists(path);
                if (exists ? File.ReadAllText(path) == text : playlists.Count == 0) return true;

                var temp = path + ".tmp";
                File.WriteAllText(temp, text);
                File.Move(temp, path, overwrite: true);
            }

            AppLog.Info("ServerMap", $"published the playlists of {playlists.Count} profile(s)");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("ServerMap", $"couldn't write {path}: {ex.Message}");
            return false;
        }
    }
}
