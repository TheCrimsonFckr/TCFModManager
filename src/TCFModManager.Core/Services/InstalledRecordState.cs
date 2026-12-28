using TCFModManager.Core.Models;

namespace TCFModManager.Core.Services;

public enum RecordState
{
    Enabled,
    Disabled,
    NotOnDisk,
}

// Whether the mod a record describes is on disk now, read from the disk alone.
public static class InstalledRecordState
{
    //
    // Judged by the files inside mod folders, or by every recorded file when the mod has none there.
    // A record with no files (installed by hand) is judged by its folder names, and one that names
    // nothing at all counts as enabled.
    //
    public static RecordState Of(string installPath, InstalledModRecord record)
    {
        var inModFolders = record.Files.Where(f => InstallPathGuard.ModFolderOf(f) is not null).ToList();
        var paths = inModFolders.Count > 0 ? inModFolders
            : record.Files.Count > 0 ? record.Files
            : [.. record.Folders.SelectMany(InstallPathGuard.PlacesFor)];

        if (paths.Count == 0) return RecordState.Enabled;

        var enabled = paths.Select(DisabledModPaths.ToEnabledRelativePath).ToList();
        if (enabled.Any(p => DisabledModPaths.ExistsUnder(installPath, p))) return RecordState.Enabled;

        return enabled.Any(p => DisabledModPaths.CounterpartOnDisk(installPath, p))
            ? RecordState.Disabled
            : RecordState.NotOnDisk;
    }
}
