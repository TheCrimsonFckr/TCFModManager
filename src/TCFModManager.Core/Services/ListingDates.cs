using TCFModManager.Core.Models;

namespace TCFModManager.Core.Services;

// The dates Browse's Newest and Recently updated sorts go by.
public static class ListingDates
{
    public static DateTimeOffset? Listed(Mod mod) => mod.CreatedAt ?? mod.PublishedAt;

    public static DateTimeOffset? Listed(Addon addon) => addon.CreatedAt ?? addon.PublishedAt;

    // The newest release that runs on sptVersion, or the newest of any when none does.
    public static DateTimeOffset? Released(Mod mod, IReadOnlyList<ModVersionSummary> versions, string? sptVersion) =>
        versions
            .Where(v => SptVersionMatcher.IsSatisfiedBy(v.SptVersionConstraint, sptVersion) == true)
            .Max(v => v.CreatedAt ?? v.PublishedAt)
        ?? versions.Max(v => v.CreatedAt ?? v.PublishedAt)
        ?? Listed(mod);

    public static DateTimeOffset? Released(Addon addon) =>
        addon.Versions?.Max(v => v.CreatedAt ?? v.PublishedAt) ?? Listed(addon);
}
