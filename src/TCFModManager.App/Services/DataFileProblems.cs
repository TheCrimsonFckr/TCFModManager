using System.Globalization;
using System.IO;
using TCFModManager.App.Localization;
using TCFModManager.Core.Services;

namespace TCFModManager.App.Services;

// What the user is told when one of the app's own data files was damaged (OPEN-103 S6).
public static class DataFileProblems
{
    public static string Describe(DamagedFile file) => file.BackupFrom is { } taken
        ? LocalizationService.Text(Strings.DataFile_RestoredFormat, NameOf(file), taken.ToString("g", CultureInfo.CurrentCulture))
        : LocalizationService.Text(Strings.DataFile_StartsEmptyFormat, NameOf(file), Path.GetRelativePath(Path.GetDirectoryName(AppPaths.DataDirectory)!, file.Copy ?? file.Path));

    private static string NameOf(DamagedFile file)
    {
        var name = Path.GetFileName(file.Path);
        if (string.Equals(Path.GetFileName(Path.GetDirectoryName(file.Path)), "themes", StringComparison.OrdinalIgnoreCase))
            return Strings.DataFile_Theme;

        return name.ToLowerInvariant() switch
        {
            "installedmods.json" => Strings.DataFile_InstalledMods,
            "modlists.json" => Strings.Nav_ModLists,
            "modgroups.json" => Strings.DataFile_ModGroups,
            "modnotes.json" => Strings.DataFile_ModNotes,
            "modlinks.json" => Strings.DataFile_ModLinks,
            "settings.json" => Strings.DataFile_Settings,
            "downloads.json" => Strings.DataFile_Downloads,
            _ => name,
        };
    }
}
