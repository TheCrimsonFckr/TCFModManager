namespace TCFModManager.Core.Services;

//
// OPEN-102 S9. Builds before v1.32.0-beta kept the user's files under other names, and only v1.32.0-beta
// to v1.37.1-beta rename them. Somebody coming straight from an older build has to go through one of those.
//
public static class SteppedUpdate
{
    public const string Version = "1.37.1-beta";

    private const string RenamedSince = "1.32.0-beta";

    private static readonly (string Old, string New)[] UserFiles =
    [
        ("installed-mods.json", "installedMods.json"),
        ("mod_lists.json", "modLists.json"),
        ("mod_groups.json", "modGroups.json"),
        ("mod_notes.json", "modNotes.json"),
        ("mod-links.json", "modLinks.json"),
    ];

    public static bool IsNeeded() => IsNeeded(AppPaths.DataDirectory, new SettingsService().Load().LastRunVersion);

    // lastRun is null for builds before v1.31.0-beta, which didn't keep it.
    internal static bool IsNeeded(string dataFolder, string? lastRun)
    {
        if (SemanticVersion.TryParse(lastRun, out var last)
            && SemanticVersion.TryParse(RenamedSince, out var renamed)
            && last.Value.CompareTo(renamed.Value) >= 0)
        {
            return false;
        }

        return UserFiles.Any(f => File.Exists(Path.Combine(dataFolder, f.Old)) && !File.Exists(Path.Combine(dataFolder, f.New)));
    }
}
