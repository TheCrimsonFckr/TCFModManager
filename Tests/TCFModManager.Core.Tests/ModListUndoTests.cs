using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

//
// OPEN-103 S8 (R4, R9): Undo last apply turns off what the list added, and nothing installed since.
//
public class ModListUndoTests : IDisposable
{
    private static readonly DateTimeOffset At = new(2026, 12, 27, 14, 0, 0, TimeSpan.Zero);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "tcfmm-undo-" + Guid.NewGuid().ToString("N"));

    public ModListUndoTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private ModListCandidate Mod(string name, int? id, bool disabled = false, string version = "1.0.0", bool isAddon = false)
    {
        var folder = Path.Combine(_root, "BepInEx", disabled ? "plugins.disabled" : "plugins", name);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, name + ".dll"), name);

        return new ModListCandidate
        {
            Name = name,
            ModId = id,
            IsAddon = isAddon,
            Version = version,
            IsDisabled = disabled,
            Folders = [name.ToLowerInvariant()],
            Entries = [new InstalledMod { Name = name, Target = InstalledModTarget.Client, FolderPath = folder, IsDisabled = disabled }],
        };
    }

    private static ModListEntry Entry(string name, int? id, string version = "1.0.0") =>
        new() { Name = name, ModId = id, VersionId = id is null ? null : 1, Version = version, Folders = id is null ? [name.ToLowerInvariant()] : [] };

    private static ModList List(ModListPolicy policy, ModListOrigin origin, params ModListEntry[] entries)
    {
        var list = new ModList { Id = Guid.NewGuid(), Name = "Fika night", Policy = policy, Origin = origin, CreatedAt = At, UpdatedAt = At };
        list.Entries.AddRange(entries);
        return list;
    }

    private static ModList Additive(params ModListEntry[] entries) => List(ModListPolicy.Additive, ModListOrigin.Imported, entries);

    // Applies the list to what is installed and gives back the undo point, through the store and off the disk again.
    private async Task<ModList> UndoPointAfter(
        ModList list, IReadOnlyList<ModListCandidate> installed, Func<IReadOnlyList<ModListAction>, ModListFetchOutcome>? fetch = null,
        IReadOnlyList<ModListDependencyPick>? dependencies = null, bool carryOn = true)
    {
        var result = await ModListApplier.ApplyAsync(
            ModListPlanner.Build(list, installed, dependencies: dependencies),
            installed,
            (fetches, _) => Task.FromResult(fetch?.Invoke(fetches) ?? new ModListFetchOutcome(fetches, [], false)),
            new ModListApplyOptions { SnapshotName = list.Name, InstallPath = _root },
            At);

        new ModListStore(Path.Combine(_root, "modLists.json")).SetSnapshot(result.Snapshot, carryOn);
        return new ModListStore(Path.Combine(_root, "modLists.json")).GetSnapshot()!;
    }

    // Every version the plan asks for arrives, except the ones named.
    private static Func<IReadOnlyList<ModListAction>, ModListFetchOutcome> AllBut(params string[] failing) => fetches =>
        new([.. fetches.Where(f => !failing.Contains(f.Name))], [.. fetches.Where(f => failing.Contains(f.Name)).Select(f => new ModListFetchFailure(f.Name, "HTTP 502"))], false);

    private static string[] Names(IEnumerable<ModListAction> actions) => [.. actions.Select(a => a.Name).Order()];

    [Fact]
    public async Task WhatTheListInstalledIsTurnedOff()
    {
        var undo = await UndoPointAfter(Additive(Entry("New", 5), Entry("Had", 6)), [Mod("Had", 6)]);

        var plan = ModListPlanner.Build(undo, [Mod("New", 5), Mod("Had", 6)]);

        Assert.Equal(["New"], Names(plan.Disable));
        Assert.Equal(["Had"], Names(plan.Keep));
        Assert.False(plan.RequiresDownloads);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(null)]
    public async Task WhatTheListEnabledIsTurnedOffAgain(int? id)
    {
        var undo = await UndoPointAfter(Additive(Entry("Off", id)), [Mod("Off", id, disabled: true)]);

        Assert.Equal(["Off"], Names(ModListPlanner.Build(undo, [Mod("Off", id)]).Disable));
    }

    [Theory]
    [InlineData(ModListPolicy.Additive, ModListOrigin.Local)]
    [InlineData(ModListPolicy.Additive, ModListOrigin.Imported)]
    [InlineData(ModListPolicy.Additive, ModListOrigin.Server)]
    [InlineData(ModListPolicy.Exclusive, ModListOrigin.Server)]
    [InlineData(ModListPolicy.Exclusive, ModListOrigin.Local)]
    public async Task AModInstalledAfterTheApplyStaysOn(ModListPolicy policy, ModListOrigin origin)
    {
        var undo = await UndoPointAfter(List(policy, origin, Entry("New", 5)), []);

        var plan = ModListPlanner.Build(undo, [Mod("New", 5), Mod("Mine", 7), Mod("ByHand", null)]);

        Assert.Equal(["New"], Names(plan.Disable));
        Assert.Single(plan.Actions);
    }

    [Theory]
    [InlineData(ModListPolicy.Additive)]
    [InlineData(ModListPolicy.Exclusive)]
    public async Task UndoingTheServersListTurnsItsModsOff_ThoughItIsTheFollowedOne(ModListPolicy policy)
    {
        var served = List(policy, ModListOrigin.Server, Entry("New", 5));
        var undo = await UndoPointAfter(served, []);

        Assert.Equal(["New"], Names(ModListPlanner.Build(undo, [Mod("New", 5)], alsoRequiredBy: served).Disable));
    }

    [Fact]
    public async Task AModTheFollowedServerNeedsStaysOn()
    {
        var served = List(ModListPolicy.Exclusive, ModListOrigin.Server, Entry("Shared", 5));
        var undo = await UndoPointAfter(Additive(Entry("Shared", 5), Entry("New", 6)), []);

        var plan = ModListPlanner.Build(undo, [Mod("Shared", 5), Mod("New", 6)], alsoRequiredBy: served);

        Assert.Equal(["New"], Names(plan.Disable));
    }

    [Fact]
    public async Task APinnedModStaysOn_AndSaysSo()
    {
        var undo = await UndoPointAfter(Additive(Entry("New", 5)), []);

        var plan = ModListPlanner.Build(undo, [Mod("New", 5)], new HashSet<string> { "new" });

        Assert.Empty(plan.Disable);
        Assert.Equal(["New"], Names(plan.Pinned));
    }

    [Fact]
    public async Task AModAlreadyTurnedOffOrRemovedIsLeftOut()
    {
        var undo = await UndoPointAfter(Additive(Entry("New", 5), Entry("Gone", 6)), []);

        Assert.Empty(ModListPlanner.Build(undo, [Mod("New", 5, disabled: true)]).Actions);
    }

    [Fact]
    public async Task WhenAnApplyStopsPartWay_OnlyWhatArrivedIsTurnedOff()
    {
        var undo = await UndoPointAfter(
            Additive(Entry("Arrived", 5), Entry("Failed", 6), Entry("WasOff", 7)),
            [Mod("WasOff", 7, disabled: true)],
            fetches => new ModListFetchOutcome(
                [.. fetches.Where(f => f.Name == "Arrived")], [new ModListFetchFailure("Failed", "no")], false));

        var plan = ModListPlanner.Build(undo, [Mod("Arrived", 5), Mod("Failed", 6), Mod("WasOff", 7)]);

        Assert.Equal(["Arrived"], Names(plan.Disable));
    }

    // ---- Applying a list again after it stopped ----

    [Theory]
    [InlineData(ModListPolicy.Additive)]
    [InlineData(ModListPolicy.Exclusive)]
    public async Task AfterAListStoppedAndWasAppliedAgain_UndoTurnsOffWhatBothAdded(ModListPolicy policy)
    {
        var list = List(policy, ModListOrigin.Local, Entry("A", 1), Entry("B", 2), Entry("C", 3));
        await UndoPointAfter(list, [Mod("Had", 9)], AllBut("C"));

        var undo = await UndoPointAfter(list, [Mod("Had", 9), Mod("A", 1), Mod("B", 2)]);
        var plan = ModListPlanner.Build(undo, [Mod("Had", 9, disabled: policy == ModListPolicy.Exclusive), Mod("A", 1), Mod("B", 2), Mod("C", 3), Mod("Mine", 10)]);

        Assert.Equal(["A", "B", "C"], Names(plan.Disable));
        Assert.Equal(policy == ModListPolicy.Exclusive ? ["Had"] : [], Names(plan.Enable));
    }

    [Fact]
    public async Task ThreeRuns_AreUndoneAsOne()
    {
        var list = Additive(Entry("A", 1), Entry("B", 2), Entry("C", 3));
        await UndoPointAfter(list, [], AllBut("B", "C"));
        await UndoPointAfter(list, [Mod("A", 1)], AllBut("C"));

        var undo = await UndoPointAfter(list, [Mod("A", 1), Mod("B", 2)]);

        Assert.Equal(["A", "B", "C"], Names(ModListPlanner.Build(undo, [Mod("A", 1), Mod("B", 2), Mod("C", 3)]).Disable));
    }

    [Fact]
    public async Task AModTheFirstRunUpdatedGoesBackToTheVersionItHad_AndOneTheUserUpdatedInBetweenStays()
    {
        var list = Additive(Entry("Listed", 1, "2.0.0"), Entry("C", 3));
        await UndoPointAfter(list, [Mod("Listed", 1), Mod("Mine", 9)], AllBut("C"));

        var undo = await UndoPointAfter(list, [Mod("Listed", 1, version: "2.0.0"), Mod("Mine", 9, version: "1.5.0")]);
        var plan = ModListPlanner.Build(undo, [Mod("Listed", 1, version: "2.0.0"), Mod("Mine", 9, version: "1.5.0"), Mod("C", 3)]);

        var back = Assert.Single(plan.Update);
        Assert.Equal(("Listed", "1.0.0"), (back.Name, back.TargetVersion));
        Assert.Equal(["C"], Names(plan.Disable));
    }

    [Fact]
    public async Task ThreeRuns_AModTheFirstUpdatedStillGoesBackToTheVersionItHad()
    {
        var list = Additive(Entry("Listed", 1, "2.0.0"), Entry("B", 2), Entry("C", 3));
        await UndoPointAfter(list, [Mod("Listed", 1)], AllBut("B", "C"));
        await UndoPointAfter(list, [Mod("Listed", 1, version: "2.0.0")], AllBut("C"));

        var undo = await UndoPointAfter(list, [Mod("Listed", 1, version: "2.0.0"), Mod("B", 2)]);

        Assert.Equal("1.0.0", Assert.Single(ModListPlanner.Build(undo, [Mod("Listed", 1, version: "2.0.0"), Mod("B", 2), Mod("C", 3)]).Update).TargetVersion);
    }

    [Fact]
    public async Task AModTheUserTurnedOffInBetweenStaysOff()
    {
        var list = Additive(Entry("A", 1), Entry("C", 3));
        await UndoPointAfter(list, [Mod("Mine", 9)], AllBut("C"));

        var undo = await UndoPointAfter(list, [Mod("A", 1), Mod("Mine", 9, disabled: true)]);

        Assert.Empty(ModListPlanner.Build(undo, [Mod("A", 1), Mod("C", 3), Mod("Mine", 9, disabled: true)]).Enable);
    }

    [Fact]
    public async Task AListThatRanToItsEnd_IsUndoneOnItsOwn()
    {
        var list = Additive(Entry("A", 1));
        await UndoPointAfter(list, []);
        list.Entries.Add(Entry("Added", 2));

        var undo = await UndoPointAfter(list, [Mod("A", 1)]);

        Assert.Equal(["Added"], Names(ModListPlanner.Build(undo, [Mod("A", 1), Mod("Added", 2)]).Disable));
    }

    [Fact]
    public async Task AnotherListIsUndoneOnItsOwn()
    {
        await UndoPointAfter(Additive(Entry("A", 1), Entry("C", 3)), [], AllBut("C"));

        var undo = await UndoPointAfter(Additive(Entry("Other", 4)), [Mod("A", 1)]);

        Assert.Equal(["Other"], Names(ModListPlanner.Build(undo, [Mod("A", 1), Mod("Other", 4)]).Disable));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task AKeepUpRunIsUndoneOnItsOwn(bool firstCarriesOn, bool secondCarriesOn)
    {
        var list = Additive(Entry("A", 1), Entry("C", 3));
        await UndoPointAfter(list, [], AllBut("C"), carryOn: firstCarriesOn);

        var undo = await UndoPointAfter(list, [Mod("A", 1)], carryOn: secondCarriesOn);

        Assert.Equal(["C"], Names(ModListPlanner.Build(undo, [Mod("A", 1), Mod("C", 3)]).Disable));
    }

    [Fact]
    public async Task ADependencyThatCameWithTheListIsTurnedOffToo()
    {
        var undo = await UndoPointAfter(
            Additive(Entry("New", 5)), [], dependencies: [new ModListDependencyPick(Entry("Library", 8), ["New"])]);

        Assert.Equal(["Library", "New"], Names(ModListPlanner.Build(undo, [Mod("New", 5), Mod("Library", 8)]).Disable));
    }

    [Fact]
    public async Task AnAddonAndAModWithTheSameNumberAreNotMixedUp()
    {
        var undo = await UndoPointAfter(Additive(Entry("New", 5)), []);

        Assert.Empty(ModListPlanner.Build(undo, [Mod("Other", 5, isAddon: true)]).Actions);
    }

    [Fact]
    public async Task WhatAnExclusiveListTurnedOffComesBack()
    {
        var undo = await UndoPointAfter(
            List(ModListPolicy.Exclusive, ModListOrigin.Local, Entry("New", 5)), [Mod("Had", 6)]);

        var plan = ModListPlanner.Build(undo, [Mod("New", 5), Mod("Had", 6, disabled: true), Mod("Mine", 7)]);

        Assert.Equal(["New"], Names(plan.Disable));
        Assert.Equal(["Had"], Names(plan.Enable));
    }

    [Fact]
    public void AnUndoPointFromAnOlderBuildWorksAsItDid()
    {
        var undo = ModListCapture.Build("Fika night", [Mod("Had", 6)], At, policy: ModListPolicy.Exclusive, isSnapshot: true);

        var plan = ModListPlanner.Build(undo, [Mod("New", 5), Mod("Had", 6, disabled: true)]);

        Assert.Equal(["New"], Names(plan.Disable));
        Assert.Equal(["Had"], Names(plan.Enable));
    }
}
