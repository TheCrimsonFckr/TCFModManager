using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

//
// OPEN-103 S12: keep up's Undo puts the update it was offered for back, and it stays back.
//
public class KeepUpUndoTests : IDisposable
{
    private static readonly DateTimeOffset At = new(2026, 12, 27, 15, 0, 0, TimeSpan.Zero);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "tcfmm-keepup-undo-" + Guid.NewGuid().ToString("N"));

    public KeepUpUndoTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private ModListStore Store() => new(Path.Combine(_root, "modLists.json"));

    private static ModList List(ModListOrigin origin, params ModListEntry[] entries)
    {
        var list = new ModList { Id = Guid.NewGuid(), Name = "Fika night", Policy = ModListPolicy.Additive, Origin = origin, CreatedAt = At, UpdatedAt = At };
        list.Entries.AddRange(entries);
        return list;
    }

    private static ModList UndoPoint(Guid? applied = null) => new()
    {
        Id = Guid.NewGuid(),
        Name = "Fika night",
        Policy = ModListPolicy.Additive,
        IsSnapshot = true,
        Added = applied is { } id ? new ModListAdditions { ListId = id } : null,
        CreatedAt = At,
        UpdatedAt = At,
    };

    private static ModListCandidate Mod(string name, int id, string version) => new()
    {
        Name = name,
        ModId = id,
        Version = version,
        Folders = [name.ToLowerInvariant()],
        Entries = [new InstalledMod { Name = name, Target = InstalledModTarget.Client, FolderPath = name }],
    };

    private static ModListAction Action(ModListActionKind kind, string name) => new() { Kind = kind, Name = name };

    private static Task<ModListApplyResult> Apply(ModList list, IReadOnlyList<ModListCandidate> installed, ModListFetch fetch, string? snapshot = "Fika night") =>
        ModListApplier.ApplyAsync(ModListPlanner.Build(list, installed), installed, fetch, new ModListApplyOptions { SnapshotName = snapshot }, At);

    [Fact]
    public async Task AnUpdatedModGoesBackToTheVersionItHad()
    {
        var served = List(ModListOrigin.Server, new ModListEntry { Name = "Sain", ModId = 5, VersionId = 52, Version = "2.0.0" });
        var result = await Apply(served, [Mod("Sain", 5, "1.0.0")], (f, _) => Task.FromResult(new ModListFetchOutcome(f, [], false)));

        var undo = ModListPlanner.Build(result.Snapshot!, [Mod("Sain", 5, "2.0.0")], alsoRequiredBy: served);

        var back = Assert.Single(undo.Actions);
        Assert.Equal((ModListActionKind.Update, "1.0.0", true), (back.Kind, back.TargetVersion, back.IsFetch));
    }

    [Fact]
    public void UndoingTheServersListLeavesTheUsersOwnListFollowed()
    {
        var mine = Store().Add(List(ModListOrigin.Local));
        var served = Store().Add(List(ModListOrigin.Server));
        Store().SetActive(mine.Id);
        Store().SetActiveServer(served.Id);
        var undo = Store().SetSnapshot(UndoPoint(served.Id))!;

        Store().FinishUndo(undo);

        Assert.Equal(mine.Id, Store().GetActiveListId());
        Assert.Equal(served.Id, Store().GetActiveServer()?.Id);
        Assert.Null(Store().GetSnapshot());
    }

    [Fact]
    public void UndoingAnotherOwnListLeavesTheFollowedOneFollowed()
    {
        var mine = Store().Add(List(ModListOrigin.Local));
        var other = Store().Add(List(ModListOrigin.Local));
        Store().SetActive(mine.Id);

        Store().FinishUndo(Store().SetSnapshot(UndoPoint(other.Id))!);

        Assert.Equal(mine.Id, Store().GetActiveListId());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UndoingTheFollowedListStopsFollowingIt(bool saysWhichList)
    {
        var mine = Store().Add(List(ModListOrigin.Local));
        Store().SetActive(mine.Id);

        Store().FinishUndo(Store().SetSnapshot(UndoPoint(saysWhichList ? mine.Id : null))!);

        Assert.Null(Store().GetActiveListId());
        Assert.Null(Store().GetSnapshot());
    }

    [Fact]
    public async Task AnApplyThatChangedNothingDoesNotReplaceTheUndoPoint()
    {
        var served = List(ModListOrigin.Server, new ModListEntry { Name = "Sain", ModId = 5, VersionId = 52, Version = "2.0.0" });

        var refused = await Apply(served, [Mod("Sain", 5, "1.0.0")],
            (_, _) => Task.FromResult(new ModListFetchOutcome([], [new ModListFetchFailure("Sain", "gone")], false)));

        Assert.False(refused.ReplacesUndoPoint);
    }

    [Fact]
    public async Task AnApplyThatChangedSomethingReplacesTheUndoPoint()
    {
        var served = List(ModListOrigin.Server,
            new ModListEntry { Name = "Sain", ModId = 5, VersionId = 52, Version = "2.0.0" },
            new ModListEntry { Name = "Other", ModId = 6, VersionId = 61, Version = "1.0.0" });
        ModListCandidate[] installed = [Mod("Sain", 5, "1.0.0")];

        var whole = await Apply(served, installed, (f, _) => Task.FromResult(new ModListFetchOutcome(f, [], false)));
        var part = await Apply(served, installed, (f, _) => Task.FromResult(new ModListFetchOutcome([f[0]], [new ModListFetchFailure("Other", "gone")], false)));
        var unasked = await Apply(served, installed, (f, _) => Task.FromResult(new ModListFetchOutcome(f, [], false)), snapshot: null);

        Assert.True(whole.ReplacesUndoPoint);
        Assert.True(part.ReplacesUndoPoint);
        Assert.False(unasked.ReplacesUndoPoint);
    }

    [Fact]
    public void AQuietCheckInBetweenDoesNotForgetWhatTheUpdateChanged()
    {
        var undo = new KeepUpUndo();
        var point = UndoPoint();

        undo.Ran(point, ["Sain"]);
        undo.Ran(null, []);

        Assert.True(undo.CanUndo(point.Id, point));
        undo.Undone();
        Assert.True(undo.IsHeld(Action(ModListActionKind.Update, "sain")));
    }

    [Fact]
    public void AnUpdateCannotBeUndoneOnceAnotherListWasApplied()
    {
        var undo = new KeepUpUndo();
        var point = UndoPoint();
        undo.Ran(point, ["Sain"]);

        Assert.True(undo.CanUndo(point.Id, point));
        Assert.False(undo.CanUndo(point.Id, UndoPoint()));
        Assert.False(undo.CanUndo(point.Id, null));
        Assert.False(undo.CanUndo(null, null));
    }

    [Fact]
    public void AnEarlierUpdateIsNotUndoneInPlaceOfALaterOne()
    {
        var undo = new KeepUpUndo();
        var first = UndoPoint();
        var second = UndoPoint();
        undo.Ran(first, ["Sain"]);
        undo.Ran(second, ["Other"]);

        Assert.False(undo.CanUndo(first.Id, second));
        Assert.True(undo.CanUndo(second.Id, second));
    }

    [Theory]
    [InlineData(ModListActionKind.Install, true)]
    [InlineData(ModListActionKind.Update, true)]
    [InlineData(ModListActionKind.Disable, true)]
    [InlineData(ModListActionKind.Manual, false)]
    [InlineData(ModListActionKind.Pinned, false)]
    public void WhatWasUndoneIsNotDoneAgain_UntilTheListChanges(ModListActionKind kind, bool held)
    {
        var undo = new KeepUpUndo();
        undo.Ran(UndoPoint(), ["Sain"]);
        Assert.False(undo.IsHeld(Action(kind, "Sain")));

        undo.Undone();
        Assert.Equal(held, undo.IsHeld(Action(kind, "Sain")));
        Assert.False(undo.IsHeld(Action(kind, "Other")));

        undo.Release();
        Assert.False(undo.IsHeld(Action(kind, "Sain")));
    }

    [Fact]
    public void AfterAnUndoThereIsNothingLeftToUndo()
    {
        var undo = new KeepUpUndo();
        var point = UndoPoint();
        undo.Ran(point, ["Sain"]);
        undo.Undone();

        Assert.False(undo.CanUndo(point.Id, point));
    }

    [Fact]
    public void AnUndoThatOnlyGotPartWayHoldsWhatItPutBack_AndCanBeTriedAgain()
    {
        var undo = new KeepUpUndo();
        var point = UndoPoint();
        undo.Ran(point, ["Sain", "Other"]);

        undo.Hold(["Sain"]);

        Assert.True(undo.IsHeld(Action(ModListActionKind.Update, "Sain")));
        Assert.False(undo.IsHeld(Action(ModListActionKind.Update, "Other")));
        Assert.True(undo.CanUndo(point.Id, point));
    }
}
