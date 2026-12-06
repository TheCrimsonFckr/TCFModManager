using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

// OPEN-87 Part D: which followed mods and addons have news.
public class FollowedModAnnouncerTests
{
    private const string Spt = "4.1.6";

    private static readonly IReadOnlySet<(int, bool)> NoneInstalled = new HashSet<(int, bool)>();

    private static FollowedMod Followed(int id, string? lastSeen, bool isAddon = false, bool gone = false) =>
        new() { Id = id, IsAddon = isAddon, Name = $"Mod {id}", LastSeenVersion = lastSeen, Gone = gone };

    private static Mod Listing(int id, params (string Version, string Constraint)[] versions) =>
        new()
        {
            Id = id,
            Name = $"Listing {id}",
            Versions = [.. versions.Select(v => new ModVersionSummary { Version = v.Version, SptVersionConstraint = v.Constraint })],
        };

    private static Addon AddonListing(int id, params string[] versions) =>
        new() { Id = id, Name = $"Addon {id}", Versions = [.. versions.Select(v => new AddonVersionSummary { Version = v })] };

    [Fact]
    public void A_first_release_for_this_SPT_is_news()
    {
        var (news, now) = FollowedModAnnouncer.Pick(
            [Followed(701, lastSeen: null)], NoneInstalled,
            [Listing(701, ("5.0.1", "4.1.x"), ("4.0.1", "~4.0.0"))], [], Spt);

        var release = Assert.Single(news);
        Assert.Equal("5.0.1", release.Version);
        Assert.Equal("5.0.1", Assert.Single(now).LastSeenVersion);
        Assert.Equal("Listing 701", now[0].Name);
    }

    [Fact]
    public void A_release_only_for_another_SPT_is_not_news()
    {
        var (news, now) = FollowedModAnnouncer.Pick(
            [Followed(650, lastSeen: null)], NoneInstalled,
            [Listing(650, ("2.0.2", "~4.0.3"))], [], Spt);

        Assert.Empty(news);
        Assert.Null(Assert.Single(now).LastSeenVersion);
    }

    [Fact]
    public void The_release_already_seen_is_not_news_again()
    {
        var (news, _) = FollowedModAnnouncer.Pick(
            [Followed(701, lastSeen: "5.0.1")], NoneInstalled,
            [Listing(701, ("5.0.1", "4.1.x"))], [], Spt);

        Assert.Empty(news);
    }

    [Fact]
    public void An_installed_followed_mod_is_left_to_the_update_notification()
    {
        var installed = new HashSet<(int, bool)> { (701, false) };

        var (news, now) = FollowedModAnnouncer.Pick(
            [Followed(701, lastSeen: "5.0.0")], installed,
            [Listing(701, ("5.0.1", "4.1.x"))], [], Spt);

        Assert.Empty(news);
        Assert.Equal("5.0.0", Assert.Single(now).LastSeenVersion);
    }

    [Fact]
    public void A_mod_sp_mod_no_longer_lists_is_marked_gone_and_not_asked_about_again()
    {
        var (news, now) = FollowedModAnnouncer.Pick([Followed(999, lastSeen: "1.0.0")], NoneInstalled, [], [], Spt);

        Assert.Empty(news);
        Assert.True(Assert.Single(now).Gone);
        Assert.Empty(FollowedModAnnouncer.ToCheck(now, NoneInstalled));
    }

    [Fact]
    public void An_addon_and_a_mod_with_the_same_number_are_told_apart()
    {
        var (news, now) = FollowedModAnnouncer.Pick(
            [Followed(10, lastSeen: "1.0.0", isAddon: true), Followed(10, lastSeen: "3.0.0")], NoneInstalled,
            [Listing(10, ("3.0.0", "4.1.x"))], [AddonListing(10, "1.0.0", "1.1.0")], Spt);

        var release = Assert.Single(news);
        Assert.True(release.IsAddon);
        Assert.Equal("1.1.0", release.Version);
        Assert.Equal(2, now.Count);
    }
}
