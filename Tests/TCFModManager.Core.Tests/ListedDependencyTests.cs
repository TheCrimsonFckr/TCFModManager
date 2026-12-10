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

    private static ModDependencyGraph Build(List<InstalledMod> scanned, List<InstalledModRecord>? records = null) =>
        ModDependencyGraph.Build(scanned, ListedDependencyLinks.Map(scanned, records ?? Records, Lists()));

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
    public void A_mod_not_installed_by_the_app_gets_no_listed_links()
    {
        var records = new List<InstalledModRecord>
        {
            new() { ModId = 1125, Name = "TGC", Version = "3.0.0", InstalledAt = DateTimeOffset.UnixEpoch, Folders = ["TGC"], IsAppManaged = false },
            Records[1],
        };
        var painter = Server("Painter");

        Assert.Empty(Build([Server("TGC"), painter], records).DisableImpact([painter]));
    }
}
