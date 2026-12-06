using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

// OPEN-87 Part B: a list following the installs of one queue run.
public class ModListFollowTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private static ModListEntry Entry(string name, int? modId, string? version, int? versionId,
        ModListEntryScope scope = ModListEntryScope.Everyone, bool isAddon = false, params string[] folders) =>
        new()
        {
            Name = name,
            ModId = modId,
            IsAddon = isAddon,
            Version = version,
            VersionId = versionId,
            Scope = scope,
            Folders = [.. folders],
        };

    private static ModListMove Move(int modId, string version, int versionId, string name = "Mod",
        bool isAddon = false, (int, bool)? parent = null, params string[] folders) =>
        new(modId, isAddon, name, versionId, version, null, folders, parent);

    [Fact]
    public void A_locked_entry_moves_to_a_newer_install()
    {
        var entries = new[] { Entry("SAIN", 10, "4.4.2", 100, ModListEntryScope.Server, folders: "sain") };

        var result = ModListFollow.Apply(entries, [Move(10, "4.4.3", 101, "SAIN", folders: "SAIN")], Now);

        var moved = Assert.Single(result.Entries);
        Assert.Equal("4.4.3", moved.Version);
        Assert.Equal(101, moved.VersionId);
        Assert.Equal(ModListEntryScope.Server, moved.Scope);
        Assert.Equal(["sain"], moved.Folders);
        var change = Assert.Single(result.Changes);
        Assert.Equal(("4.4.2", "4.4.3", false), (change.From, change.To, change.Added));
    }

    [Fact]
    public void An_unlocked_entry_stays_unlocked()
    {
        var entries = new[] { Entry("SAIN", 10, null, null) };

        var result = ModListFollow.Apply(entries, [Move(10, "4.4.3", 101)], Now);

        Assert.False(result.ChangedAnything);
        Assert.Null(Assert.Single(result.Entries).VersionId);
    }

    [Fact]
    public void An_install_older_than_the_entry_changes_nothing()
    {
        var entries = new[] { Entry("SAIN", 10, "4.5.0", 110) };

        var result = ModListFollow.Apply(entries, [Move(10, "4.4.3", 101)], Now);

        Assert.False(result.ChangedAnything);
        Assert.Equal("4.5.0", Assert.Single(result.Entries).Version);
    }

    [Fact]
    public void A_mod_and_an_addon_with_the_same_number_are_different_entries()
    {
        var entries = new[] { Entry("Preset", 10, "1.0.0", 5, isAddon: true) };

        var result = ModListFollow.Apply(entries, [Move(10, "2.0.0", 6)], Now);

        Assert.False(result.ChangedAnything);
    }

    [Fact]
    public void A_dependency_the_update_brought_in_joins_with_its_parents_scope()
    {
        var entries = new[] { Entry("SAIN", 10, "4.4.2", 100, ModListEntryScope.Client) };

        var result = ModListFollow.Apply(entries,
        [
            Move(10, "4.4.3", 101, "SAIN"),
            Move(20, "1.2.0", 200, "BigBrain", parent: (10, false), folders: "BigBrain"),
        ], Now);

        Assert.Equal(2, result.Entries.Count);
        var added = Assert.Single(result.Entries, e => e.ModId == 20);
        Assert.Equal(ModListEntryScope.Client, added.Scope);
        Assert.Equal("1.2.0", added.Version);
        Assert.Equal(Now, added.AddedAt);
        Assert.Contains(result.Changes, c => c.ModId == 20 && c.Added);
    }

    [Fact]
    public void A_dependency_of_a_mod_that_did_not_move_here_is_not_added()
    {
        var entries = new[] { Entry("Other", 30, "1.0.0", 300) };

        var result = ModListFollow.Apply(entries,
        [
            Move(10, "4.4.3", 101, "SAIN"),
            Move(20, "1.2.0", 200, "BigBrain", parent: (10, false)),
        ], Now);

        Assert.False(result.ChangedAnything);
        Assert.Single(result.Entries);
    }

    [Fact]
    public void A_dependency_already_on_the_list_moves_rather_than_joins_twice()
    {
        var entries = new[] { Entry("SAIN", 10, "4.4.2", 100), Entry("BigBrain", 20, "1.1.0", 199) };

        var result = ModListFollow.Apply(entries,
        [
            Move(10, "4.4.3", 101, "SAIN"),
            Move(20, "1.2.0", 200, "BigBrain", parent: (10, false)),
        ], Now);

        Assert.Equal(2, result.Entries.Count);
        Assert.All(result.Changes, c => Assert.False(c.Added));
        Assert.Equal("1.2.0", result.Entries.Single(e => e.ModId == 20).Version);
    }

    [Theory]
    [InlineData(null, "1.0.0", true)]
    [InlineData("1.0.0", "1.1.0", true)]
    [InlineData("1.1.0", "1.1.0", false)]
    [InlineData("1.2.0", "1.1.0", false)]
    public void Only_a_forward_install_counts(string? previous, string installed, bool forward) =>
        Assert.Equal(forward, ModListFollow.IsForward(previous, installed));
}
