using System.IO;
using TCFModManager.Core.Services;

namespace TCFModManager.App.Services;

public sealed class KeepUpInstalls
{
    private readonly JsonFile<Dictionary<string, List<string>>> _file =
        new(Path.Combine(AppPaths.DataDirectory, "keptUpInstalls.json"));

    public static string Key(int modId, bool isAddon) => (isAddon ? "addon:" : "mod:") + modId;

    public IReadOnlySet<string> For(Guid listId) =>
        Load().TryGetValue(listId.ToString("N"), out var keys)
            ? keys.ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);

    public void Set(Guid listId, IEnumerable<string> keys)
    {
        var all = Load();
        var id = listId.ToString("N");
        var kept = keys.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

        if (kept.Count == 0 && !all.Remove(id)) return;
        if (kept.Count > 0) all[id] = kept;

        try
        {
            _file.Write(all);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("ServerMap", $"keep up: couldn't save what it installed: {ex.Message}");
        }
    }

    private Dictionary<string, List<string>> Load()
    {
        try
        {
            return _file.Read() ?? [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("ServerMap", $"keep up: couldn't read what it installed: {ex.Message}");
            return [];
        }
    }
}
