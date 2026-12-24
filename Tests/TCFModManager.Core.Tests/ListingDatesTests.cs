using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

public class ListingDatesTests
{
    private static DateTimeOffset Day(int day) => new(2026, 12, day, 0, 0, 0, TimeSpan.Zero);

    private static ModVersionSummary Release(string version, string spt, int published, int? created = null) => new()
    {
        Version = version,
        SptVersionConstraint = spt,
        PublishedAt = Day(published),
        CreatedAt = created is { } day ? Day(day) : null,
    };

    private static Mod Listing(params ModVersionSummary[] versions) => new()
    {
        Id = 1,
        CreatedAt = Day(1),
        PublishedAt = Day(2),
        UpdatedAt = Day(24),
        Versions = [.. versions],
    };

    private static DateTimeOffset? Released(Mod mod, string? spt = "5.0.0") => ListingDates.Released(mod, mod.Versions!, spt);

    [Fact]
    public void Listed_IsWhenTheListingWasCreated()
    {
        var mod = Listing(Release("1.0.0", "~5.0.0", 20));
        Assert.Equal(Day(1), ListingDates.Listed(mod));

        mod.CreatedAt = null;
        Assert.Equal(Day(2), ListingDates.Listed(mod));
    }

    [Fact]
    public void Released_IgnoresTheListingsOwnUpdatedDate() =>
        Assert.Equal(Day(20), Released(Listing(Release("1.0.0", "~5.0.0", 20))));

    [Fact]
    public void Released_LeavesOutReleasesForAnotherSpt()
    {
        var mod = Listing(Release("2.0.0", "~5.0.0", 20), Release("1.0.0", "~4.1.0", 10));

        Assert.Equal(Day(10), Released(mod, "4.1.6"));
        Assert.Equal(Day(20), Released(mod, "5.0.0"));
    }

    [Theory]
    [InlineData("4.0.13")]
    [InlineData(null)]
    public void Released_IsTheNewestOfAny_WhenNoneFits(string? spt) =>
        Assert.Equal(Day(20), Released(Listing(Release("2.0.0", "~5.0.0", 20), Release("1.0.0", "~4.1.0", 10)), spt));

    [Fact]
    public void Released_GoesByDateNotVersionNumber() =>
        Assert.Equal(Day(22), Released(Listing(Release("2.0.0", "~5.0.0", 20), Release("1.9.1", "~5.0.0", 22))));

    [Fact]
    public void Released_PrefersCreatedOverPublished() =>
        Assert.Equal(Day(18), Released(Listing(Release("1.0.0", "~5.0.0", published: 20, created: 18))));

    [Fact]
    public void Released_WithNoReleases_IsWhenItWasListed() => Assert.Equal(Day(1), Released(Listing()));

    [Fact]
    public void Released_Addon_IsItsNewestRelease_ThenWhenItWasListed()
    {
        var addon = new Addon
        {
            Id = 1,
            CreatedAt = Day(1),
            UpdatedAt = Day(24),
            Versions = [new() { PublishedAt = Day(9) }, new() { PublishedAt = Day(12), CreatedAt = Day(11) }],
        };
        Assert.Equal(Day(11), ListingDates.Released(addon));

        addon.Versions = null;
        Assert.Equal(Day(1), ListingDates.Released(addon));
    }
}
