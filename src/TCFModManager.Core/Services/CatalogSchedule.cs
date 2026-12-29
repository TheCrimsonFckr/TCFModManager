namespace TCFModManager.Core.Services;

// When the mod and addon catalogs are read again by themselves (OPEN-107 Q3).
public static class CatalogSchedule
{
    // As long as sp-mod can hand out the same saved copy.
    public static readonly TimeSpan ReadAgainAfter = TimeSpan.FromHours(2);

    // After a read that failed.
    public static readonly TimeSpan TryAgainAfter = TimeSpan.FromMinutes(20);

    public static bool IsDue(DateTimeOffset? readAt, DateTimeOffset now) =>
        readAt is not { } at || at > now || now - at >= ReadAgainAfter;
}
