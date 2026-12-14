using TCFModManager.Core.Services;

namespace TCFModManager.App.Services;

// Reads SPT's own clean-up settings in this install's core.json.
public static class ProfileFixActions
{
    public static bool StripsOnStartFor(string? installPath) =>
        SptProfileFixes.ReadStripsOnStart(SptProfileFixes.ConfigPath(installPath));

    public static SptProfileFixKind KindFor(string? installPath) =>
        SptProfileFixes.ReadKind(SptProfileFixes.ConfigPath(installPath));
}
