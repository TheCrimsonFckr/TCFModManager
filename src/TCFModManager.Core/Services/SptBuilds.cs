using TCFModManager.Core.Models;

namespace TCFModManager.Core.Services;

// Which of a version's files an SPT version takes.
public static class SptBuilds
{
    public static ModVersion For(ModVersion version, string? sptVersion) =>
        Pick(version, sptVersion) is { } build ? version.With(build) : version;

    // Null when the version has a single file, or none of them is for this SPT. Of several that fit, the one for the newest SPT.
    public static ModVersionBuild? Pick(ModVersion version, string? sptVersion) => Pick(version.Builds, sptVersion);

    // Whether the installed release has several files on sp-mod and one of them is for this SPT.
    public static bool HasFileFor(string? installedVersion, IReadOnlyList<ModVersionSummary>? published, string? sptVersion) =>
        Pick(InstalledSptFit.Release(installedVersion, published)?.Builds, sptVersion) is not null;

    private static ModVersionBuild? Pick(IReadOnlyList<ModVersionBuild>? versionBuilds, string? sptVersion) =>
        versionBuilds is not { Count: > 1 } builds
            ? null
            : builds
                .Where(b => !string.IsNullOrWhiteSpace(b.Link) && SptVersionMatcher.IsSatisfiedBy(b.SptVersionConstraint, sptVersion) == true)
                .OrderByDescending(b => SptVersionRange.TryParse(b.SptVersionConstraint, out var bounds) ? bounds.Min : null)
                .ThenByDescending(b => b.Id)
                .FirstOrDefault();
}
