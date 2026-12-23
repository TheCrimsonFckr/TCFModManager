using TCFModManager.Core.Models;

namespace TCFModManager.Core.Services;

// Which of a version's files an SPT version takes.
public static class SptBuilds
{
    public static ModVersion For(ModVersion version, string? sptVersion) =>
        Pick(version, sptVersion) is { } build ? version.With(build) : version;

    // Null when the version has a single file, or none of them is for this SPT. Of several that fit, the one for the newest SPT.
    public static ModVersionBuild? Pick(ModVersion version, string? sptVersion) =>
        version.Builds is not { Count: > 1 } builds
            ? null
            : builds
                .Where(b => !string.IsNullOrWhiteSpace(b.Link) && SptVersionMatcher.IsSatisfiedBy(b.SptVersionConstraint, sptVersion) == true)
                .OrderByDescending(b => SptVersionRange.TryParse(b.SptVersionConstraint, out var bounds) ? bounds.Min : null)
                .ThenByDescending(b => b.Id)
                .FirstOrDefault();
}
