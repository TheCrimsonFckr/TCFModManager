using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

public class ListedDependencyTests
{
    private static InstalledMod Server(string name, bool disabled = false, string? guid = null, params ModDependencyRef[] dependencies) =>
        new()
        {
            Name = name,
            Guid = guid,
            Target = InstalledModTarget.Server,
            FolderPath = Path.Combine("C:", "SPT", "user", disabled ? "mods.disabled" : "mods", name),
            IsDisabled = disabled,
            Dependencies = dependencies,
        };

    private static InstalledModRecord Record(int modId, string name, string version) =>
        new() { ModId = modId, Name = name, Version = version, InstalledAt = DateTimeOffset.UnixEpoch, Folders = [name] };

    private static readonly List<InstalledModRecord> Records = [Record(1125, "TGC", "3.0.0"), Record(1025, "Painter", "3.0.1")];

    private static Dictionary<string, ListedDependencyStore.Entry> Lists() =>
        new(StringComparer.OrdinalIgnoreCase)
        {
            [ListedDependencyStore.Key(1125, "3.0.0")] = new()
            {
                Dependencies =
                [
                    new() { ModId = 1025, Name = "Painter", Guid = "com.moxopixel.painter" },
                    new() { ModId = 2310, Name = "WTT-CommonLib" },
                ],
            },
        };

    private static Dictionary<string, int> TgcGuid() => new(StringComparer.OrdinalIgnoreCase) { ["com.emilanderss0n.tgc"] = 1125 };

    private static ModDependencyGraph Build(
        List<InstalledMod> scanned,
        List<InstalledModRecord>? records = null,
        ModLinks? links = null,
        Dictionary<string, int>? guidOwners = null) =>
        ModDependencyGraph.Build(
            scanned,
            ListedDependencyLinks.Map(scanned, ListedDependencyLinks.Dependents(scanned, records ?? Records, links, guidOwners), Lists()));

    [Fact]
    public void Disabling_a_listed_dependency_reaches_its_dependent()
    {
        var tgc = Server("TGC");
        var painter = Server("Painter");
        var graph = Build([tgc, painter]);

        var link = Assert.Single(graph.DisableImpact([painter]));
        Assert.Same(tgc, link.Dependent);
        Assert.False(link.IsSoft);
        Assert.True(link.IsListed);
    }

    [Fact]
    public void Without_the_lists_nothing_is_reached()
    {
        var painter = Server("Painter");
        Assert.Empty(ModDependencyGraph.Build([Server("TGC"), painter]).DisableImpact([painter]));
    }

    [Fact]
    public void Enabling_the_dependent_offers_the_disabled_dependency_and_it_counts_as_missing()
    {
        var tgc = Server("TGC");
        var painter = Server("Painter", disabled: true);
        var graph = Build([tgc, painter]);

        Assert.Same(painter, Assert.Single(graph.EnableRequirements([tgc])).Dependency);
        Assert.Equal("Painter", Assert.Single(graph.MissingFor([tgc], new HashSet<string>())).Identifier);
    }

    [Fact]
    public void A_hand_installed_dependency_is_found_by_its_guid()
    {
        var tgc = Server("TGC");
        var painter = Server("PainterByHand", guid: "com.moxopixel.painter");
        var graph = Build([tgc, painter], [Records[0]]);

        Assert.Same(tgc, Assert.Single(graph.DisableImpact([painter])).Dependent);
    }

    [Fact]
    public void What_the_mod_declares_wins_over_the_listing()
    {
        var tgc = Server("TGC", dependencies: new ModDependencyRef("Painter", IsSoft: true));
        var painter = Server("Painter");
        var graph = Build([tgc, painter]);

        var link = Assert.Single(graph.DependenciesOf(tgc));
        Assert.True(link.IsSoft);
        Assert.False(link.IsListed);
    }

    [Fact]
    public void A_confirmed_hand_install_gets_listed_links_and_reads_like_an_app_install()
    {
        var records = new List<InstalledModRecord>
        {
            new() { ModId = 1125, Name = "TGC", Version = "3.0.0", InstalledAt = DateTimeOffset.UnixEpoch, Folders = ["TGC"], IsAppManaged = false },
            Records[1],
        };
        var tgc = Server("TGC");
        var painter = Server("Painter");

        var link = Assert.Single(Build([tgc, painter], records).DisableImpact([painter]));
        Assert.Same(tgc, link.Dependent);
        Assert.False(link.IsByHand);
    }

    [Fact]
    public void A_linked_hand_install_uses_the_version_its_files_report()
    {
        var tgc = new InstalledMod
        {
            Name = "TGCByHand",
            Version = "3.0.0",
            Target = InstalledModTarget.Server,
            FolderPath = Path.Combine("C:", "SPT", "user", "mods", "TGCByHand"),
        };
        var painter = Server("Painter");
        var links = new ModLinks { Folders = { ["TGCByHand"] = new ModLink(1125, IsAddon: false) } };

        var link = Assert.Single(Build([tgc, painter], [Records[1]], links).DisableImpact([painter]));
        Assert.Same(tgc, link.Dependent);
        Assert.True(link.IsByHand);
    }

    [Fact]
    public void A_hand_install_is_found_by_a_guid_only_one_listing_carries()
    {
        var tgc = Server("TGCByHand", guid: "com.emilanderss0n.tgc");
        var painter = Server("Painter");

        var dependents = ListedDependencyLinks.Dependents(
            [tgc, painter], [Records[1]], guidOwners: TgcGuid());

        var dependent = Assert.Single(dependents, d => d.ByHand);
        Assert.Equal(1125, dependent.ModId);
        Assert.Null(dependent.Version);
        Assert.Same(tgc, Assert.Single(dependent.Entries));
    }

    [Fact]
    public void A_hand_install_with_no_link_or_known_guid_is_not_a_dependent()
    {
        var painter = Server("Painter");

        Assert.Empty(Build([Server("TGCByHand", guid: "com.someone.else"), painter], [Records[1]],
            guidOwners: new(StringComparer.OrdinalIgnoreCase) { ["com.emilanderss0n.tgc"] = 1125 }).DisableImpact([painter]));
    }

    [Fact]
    public void A_record_wins_over_a_hand_copy_of_the_same_mod()
    {
        var tgc = Server("TGC");
        var copy = Server("TGCByHand", guid: "com.emilanderss0n.tgc");
        var painter = Server("Painter");

        var dependents = ListedDependencyLinks.Dependents(
            [tgc, copy, painter], Records, guidOwners: TgcGuid());

        Assert.DoesNotContain(dependents, d => d.ByHand);
    }
}
