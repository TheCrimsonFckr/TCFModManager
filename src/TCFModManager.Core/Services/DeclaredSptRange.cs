using SemVersion = SemanticVersioning.Version;
using SemRange = SemanticVersioning.Range;

namespace TCFModManager.Core.Services;

//
// OPEN-95 item 6: whether SPT's own mod loader accepts the SPT range a 4.x server mod declares in its
// DLL. When one enabled server mod's range rejects the running SPT, ModValidator logs
// modloader-no_mods_loaded and loads no server mod at all.
//
// Read the way the server reads it - the same SemanticVersioning library, loose, with pre-releases -
// not the way sp-mod reads constraints (SptVersionMatcher): "~4.0" is the 4.0 line here, all of 4.x
// there.
//
public static class DeclaredSptRange
{
    // Null when either is missing or can't be read.
    public static bool? Accepts(string? declared, string? sptVersion)
    {
        if (string.IsNullOrWhiteSpace(declared) || string.IsNullOrWhiteSpace(sptVersion)) return null;
        if (SptVersionMatcher.ParseVersion(sptVersion) is not { } parsed) return null;

        try
        {
            var version = new SemVersion(parsed.Major, Math.Max(parsed.Minor, 0), Math.Max(parsed.Build, 0));
            return new SemRange(declared, true).IsSatisfied(version, true);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
