namespace TCFModManager.Core.Services;

// OPEN-92 Q11: profile ids, matched against a profile file's name, that a profile check leaves out.
public static class ProfileSkip
{
    public static bool Skips(this IReadOnlySet<string>? skip, string profileFile) =>
        skip is { Count: > 0 } && skip.Contains(Path.GetFileNameWithoutExtension(profileFile));
}
