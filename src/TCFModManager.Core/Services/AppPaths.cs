namespace TCFModManager.Core.Services;

// 
// Resolves this app's own Data and Staging folders, both located next to the running exe
// (AppContext.BaseDirectory) rather than %LocalAppData%.
// 
public static class AppPaths
{
    private static readonly string DataDir = ResolveDirectory("data", "Data");
    private static readonly string StagingDir = Path.Combine(AppContext.BaseDirectory, "staging");

    // TEMPORARY, ADDED IN v1.32.0 - DELETE WHEN THE APP LEAVES BETA, with DataFolderMigration.
    // What became of an older build's Data\ folder, for DataFolderMigration.Run to log.
    internal static DataFolderMigration.Outcome DataRename { get; private set; }

    public static string DataDirectory => DataDir;

    // Default destination for manually-fetched mod archives (see
    // DownloadsViewModel.DestinationFolder) - a "staging" subfolder next to the exe. Can be
    // overridden per-download via the Downloads page's Browse... button.
    public static string StagingDirectory => StagingDir;

    //
    // Where a removed mod's config files are moved when the user chooses to keep them (see
    // ModConfigFiles). Created on first use rather than at startup, so it only exists once
    // something has actually been kept.
    //
    // Under Data\ rather than beside the exe, alongside the Configs page's own backups - both are
    // the app's copies of somebody's config files and there is no reason for them to live in
    // different places.
    //
    public static string LegacyConfigsDirectory => Path.Combine(DataDir, "legacyConfigs");

    private static string ResolveDirectory(string name, string oldName)
    {
        var dir = Path.Combine(AppContext.BaseDirectory, name);
        DataRename = DataFolderMigration.Rename(AppContext.BaseDirectory, oldName, name);
        Directory.CreateDirectory(dir);
        return dir;
    }
}
