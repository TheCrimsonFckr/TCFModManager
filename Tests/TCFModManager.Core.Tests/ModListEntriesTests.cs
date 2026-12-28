using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

public class ModListEntriesTests
{
    private static ModListEntry Entry(string name, int? modId = null, bool isAddon = false) =>
        new() { Name = name, ModId = modId, IsAddon = isAddon };

    [Fact]
    public void SameMod_MatchesOnModIdWhateverTheNameSays()
    {
        Assert.True(ModListEntries.SameMod(Entry("Realism", 1), Entry("SPT Realism Mod", 1)));
    }

    [Fact]
    public void SameMod_SeparatesAnAddonFromAModWithTheSameNumber()
    {
        // sp-mod.com numbers addons in their own sequence, so these are two unrelated things.
        Assert.False(ModListEntries.SameMod(Entry("Realism", 116), Entry("A preset", 116, isAddon: true)));
    }

    [Fact]
    public void SameMod_FallsBackToTheNameIgnoringCaseAndPadding()
    {
        Assert.True(ModListEntries.SameMod(Entry("  Hand-built thing "), Entry("hand-built THING")));
        Assert.False(ModListEntries.SameMod(Entry("Hand-built thing"), Entry("Something else")));
    }

    [Fact]
    public void SameMod_UsesTheNameWhenOnlyOneSideCarriesAnId()
    {
        // A mod added from the catalog and the folder the scanner found for it have only the name
        // in common until one of them resolves.
        Assert.True(ModListEntries.SameMod(Entry("Realism", 1), Entry("Realism")));
    }

    private static ModListEntry At(string name, int modId, string version, ModListEntryScope? scope = null) =>
        new() { Name = name, ModId = modId, Version = version, VersionId = modId * 10, Folders = [name.ToLowerInvariant()], Scope = scope };

    private static IEnumerable<string> Said(IEnumerable<ModListEntry> entries) =>
        entries.Select(e => $"{e.Name} {e.Version} {e.Scope}".TrimEnd()).Order(StringComparer.Ordinal);

    [Fact]
    public void Reapply_KeepsEveryEditWhenTheListIsUnchanged()
    {
        ModListEntry[] before = [At("SAIN", 1, "1.0"), At("Realism", 2, "2.0"), At("Looting", 3, "3.0")];
        ModListEntry[] edited = [At("SAIN", 1, "1.0", ModListEntryScope.Server), At("Looting", 3, "3.0"), Entry("Ammo", 4)];
        ModListEntry[] now = [At("SAIN", 1, "1.0"), At("Realism", 2, "2.0"), At("Looting", 3, "3.0")];

        var result = ModListEntries.Reapply(before, edited, now);

        Assert.Equal(["Ammo", "Looting 3.0", "SAIN 1.0 Server"], Said(result));
        Assert.Same(now[2], result.Single(e => e.Name == "Looting"));
        Assert.False(ModListEntries.SameContents(result, now));
    }

    [Fact]
    public void Reapply_KeepsWhatChangedOnTheListMeanwhile()
    {
        ModListEntry[] before = [At("SAIN", 1, "1.0"), At("Realism", 2, "2.0"), At("Looting", 3, "3.0")];
        ModListEntry[] edited = [.. before, Entry("Ammo", 4)];
        ModListEntry[] now = [At("SAIN", 1, "1.1"), At("Looting", 3, "3.0"), At("Fika", 5, "5.0")];

        Assert.Equal(["Ammo", "Fika 5.0", "Looting 3.0", "SAIN 1.1"], Said(ModListEntries.Reapply(before, edited, now)));
    }

    [Fact]
    public void Reapply_DoesNotBringBackAModTakenOffTheListMeanwhile()
    {
        ModListEntry[] before = [At("SAIN", 1, "1.0"), At("Realism", 2, "2.0")];
        ModListEntry[] edited = [At("SAIN", 1, "1.0", ModListEntryScope.Client), At("Realism", 2, "2.0")];

        var result = ModListEntries.Reapply(before, edited, [before[1]]);

        Assert.Equal(["Realism 2.0"], Said(result));
        Assert.True(ModListEntries.SameContents(result, [before[1]]));
    }

    [Fact]
    public void Reapply_TakesTheEditWhenAnEntryChangedInBothPlaces()
    {
        ModListEntry[] before = [At("SAIN", 1, "1.0")];

        Assert.Equal(
            ["SAIN 1.0 Server"],
            Said(ModListEntries.Reapply(before, [At("SAIN", 1, "1.0", ModListEntryScope.Server)], [At("SAIN", 1, "1.1")])));
    }

    [Fact]
    public void Reapply_AddsAModOnceWhenItWasAddedInBothPlaces()
    {
        var result = ModListEntries.Reapply([], [Entry("SAIN", 1)], [At("SAIN", 1, "1.0")]);

        Assert.Equal(["SAIN 1.0"], Said(result));
    }

    [Fact]
    public void Reapply_LeavesARemovedModOff()
    {
        ModListEntry[] before = [At("SAIN", 1, "1.0"), Entry("A preset", 1, isAddon: true)];

        var result = ModListEntries.Reapply(before, [before[1]], [At("SAIN", 1, "1.1"), before[1]]);

        Assert.Equal(["A preset"], Said(result));
    }

    [Fact]
    public void SameContents_IgnoresTheOrderAndSeesEveryChange()
    {
        ModListEntry[] list = [At("SAIN", 1, "1.0"), At("Realism", 2, "2.0")];

        Assert.True(ModListEntries.SameContents(list, [At("Realism", 2, "2.0"), At("SAIN", 1, "1.0")]));
        Assert.False(ModListEntries.SameContents(list, [list[0]]));
        Assert.False(ModListEntries.SameContents([list[0]], list));
        Assert.False(ModListEntries.SameContents(list, [list[0], At("Realism", 2, "2.1")]));
        Assert.False(ModListEntries.SameContents(list, [list[0], At("Realism", 2, "2.0", ModListEntryScope.Client)]));
        Assert.False(ModListEntries.SameContents(list, [list[0], At("Looting", 3, "3.0")]));
    }

    [Fact]
    public void Sorted_PutsEntriesInNameOrder()
    {
        var sorted = ModListEntries.Sorted([Entry("SAIN"), Entry("amanda"), Entry("Realism")]);

        Assert.Equal(["amanda", "Realism", "SAIN"], sorted.Select(e => e.Name));
    }

    [Fact]
    public void ForCatalogMod_NamesTheModWithoutPinningAVersion()
    {
        // Unpinned on purpose: a version invented from the cache would name a build nobody here has
        // run. No pin means the newest published, which is what the planner installs.
        var entry = ModListEntries.ForCatalogMod(2426, "  Realism  ", " com.fontaine.realism ");

        Assert.Equal("Realism", entry.Name);
        Assert.Equal(2426, entry.ModId);
        Assert.Equal("com.fontaine.realism", entry.Guid);
        Assert.Null(entry.Version);
        Assert.Null(entry.VersionId);
        Assert.False(entry.IsPinned);
        Assert.True(entry.IsResolved);
    }

    [Fact]
    public void ForCatalogMod_LeavesAnEmptyGuidNull()
    {
        Assert.Null(ModListEntries.ForCatalogMod(2426, "Realism", "   ").Guid);
    }
}
