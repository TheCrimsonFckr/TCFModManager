namespace TCFModManager.Core.Services;

// v2.0.0: what builds before v1.26.0-beta left behind and no build makes any more. Run once.
public static class BetaLeftovers
{
    private static readonly string[] NotificationBackups = ["update_notifications.json", "updateNotifications.json"];

    // The folders it removed.
    public static IReadOnlyList<string> Tidy(string stagingFolder, string dataFolder)
    {
        var removed = new List<string>();

        if (IsEmptyFolder(stagingFolder)) TryDelete(stagingFolder, recursive: false, removed);

        foreach (var name in NotificationBackups)
        {
            var folder = Path.Combine(dataFolder, "backups", name);
            if (Directory.Exists(folder)) TryDelete(folder, recursive: true, removed);
        }

        return removed;
    }

    private static bool IsEmptyFolder(string folder)
    {
        try
        {
            return Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void TryDelete(string folder, bool recursive, List<string> removed)
    {
        try
        {
            Directory.Delete(folder, recursive);
            removed.Add(folder);
            AppLog.Info("Paths", $"removed {folder}, left over from an older build");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("Paths", $"couldn't remove {folder}: {ex.Message}");
        }
    }
}
