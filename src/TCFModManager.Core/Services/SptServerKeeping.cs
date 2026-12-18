namespace TCFModManager.Core.Services;

public static class SptServerKeeping
{
    public static bool KeepsModdedContent(string? sptVersion)
    {
        if (!SemanticVersion.TryParse(sptVersion, out var v)) return false;
        return v.Value.Major >= 5
            || (v.Value.Major == 4 && (v.Value.Minor > 1 || (v.Value.Minor == 1 && v.Value.Patch >= 7)));
    }
}
