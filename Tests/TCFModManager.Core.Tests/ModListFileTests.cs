using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

public class ModListFileTests
{
    private static readonly DateTimeOffset Timestamp = new(2026, 8, 29, 21, 0, 0, TimeSpan.Zero);

    private static ModList List(
        ModListOrigin origin = ModListOrigin.Local,
        bool isSnapshot = false,
        params ModListEntry[] entries)
    {
        var list = new ModList
        {
            Id = Guid.NewGuid(),
            Name = "Fika night",
            Description = "what we play on Thursdays",
            Revision = 3,
            Origin = origin,
            Policy = ModListPolicy.Exclusive,
            SptVersion = "3.11.3",
            IsSnapshot = isSnapshot,
            CreatedAt = Timestamp,
            UpdatedAt = Timestamp,
        };

        list.Entries.AddRange(entries);
        return list;
    }

    private static ModListEntry Entry(string name, int? modId = null, int? versionId = null, string? version = null) =>
        new() { Name = name, ModId = modId, VersionId = versionId, Version = version };

    private static ModListImport ReadWithSource(string address, ModListOrigin origin) =>
        ModListFile.Read($$"""
            { "SchemaVersion": 1, "List": { "Id": "11111111-1111-1111-1111-111111111111", "Name": "Fika night", "CreatedAt": "2026-12-01T00:00:00Z",
              "Entries": [ { "Name": "SAIN", "ModId": 791 } ],
              "SpModSource": { "ListId": 4242, "Url": {{System.Text.Json.JsonSerializer.Serialize(address)}}, "ReadAt": "2026-12-01T00:00:00Z" } } }
            """, "x", origin);

    public static TheoryData<string, ModListOrigin> NotSpModLists()
    {
        var data = new TheoryData<string, ModListOrigin>();
        foreach (var origin in new[] { ModListOrigin.Imported, ModListOrigin.Server })
        {
            data.Add(@"\\evil.example\share\run.exe", origin);
            data.Add(@"C:\Windows\System32\calc.exe", origin);
            data.Add("file:///C:/Windows/System32/calc.exe", origin);
            data.Add("https://evil.example/list/4242/fika-night", origin);
            data.Add("https://sp-mod.com.evil.example/list/4242/fika-night", origin);
            data.Add("https://sp-mod.com@evil.example/list/4242/fika-night", origin);
            data.Add("https://sp-mod.com/mod/791/sain", origin);
            data.Add("", origin);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(NotSpModLists))]
    public void AnAddressThatIsNotAnSpModListIsLeftOut(string address, ModListOrigin origin)
    {
        var read = ReadWithSource(address, origin);

        Assert.True(read.Succeeded, read.Failure?.ToString());
        Assert.Null(read.List!.SpModSource);
        Assert.Equal(791, Assert.Single(read.List.Entries).ModId);
    }

    [Theory]
    [InlineData(ModListOrigin.Imported)]
    [InlineData(ModListOrigin.Server)]
    public void AnSpModListAddressIsKept(ModListOrigin origin) =>
        Assert.Equal("https://sp-mod.com/list/4242/fika-night",
            ReadWithSource("https://sp-mod.com/list/4242/fika-night", origin).List!.SpModSource?.Url);

    [Fact]
    public void AListSurvivesTheRoundTrip()
    {
        var list = List(entries: [Entry("SAIN", 2426, 55, "3.2.0"), Entry("FixPluginTypesSerialization")]);

        var read = ModListFile.Read(ModListFile.Write(list));

        Assert.True(read.Succeeded);
        var imported = read.List!;
        Assert.Equal(list.Id, imported.Id);
        Assert.Equal("Fika night", imported.Name);
        Assert.Equal("what we play on Thursdays", imported.Description);
        Assert.Equal(3, imported.Revision);
        Assert.Equal(ModListPolicy.Exclusive, imported.Policy);
        Assert.Equal("3.11.3", imported.SptVersion);
        Assert.Equal(2, imported.Entries.Count);

        var sain = imported.Entries.Single(e => e.Name == "SAIN");
        Assert.Equal(2426, sain.ModId);
        Assert.Equal(55, sain.VersionId);
        Assert.Equal("3.2.0", sain.Version);
        Assert.True(sain.IsPinned);
        Assert.Single(imported.Unresolved);
    }

    [Fact]
    public void AnImportedListIsReadOnly()
    {
        var read = ModListFile.Read(ModListFile.Write(List(entries: [Entry("SAIN", 2426)])));

        Assert.Equal(ModListOrigin.Imported, read.List!.Origin);
        Assert.False(read.List.IsEditable);
    }

    [Fact]
    public void TheAuthorBecomesTheSource()
    {
        var read = ModListFile.Read(ModListFile.Write(List(), author: "Dave"));

        Assert.Equal("Dave", read.List!.Source);
    }

    [Fact]
    public void ALocalListNeverExportsASource()
    {
        var list = new ModList
        {
            Id = Guid.NewGuid(),
            Name = "Forked before the fix",
            Origin = ModListOrigin.Local,
            Source = "86.140.28.231:6969",
            CreatedAt = Timestamp,
            UpdatedAt = Timestamp,
        };

        var json = ModListFile.Write(list);

        Assert.DoesNotContain("86.140.28.231", json);
        Assert.Null(ModListFile.Read(json).List!.Source);
    }

    [Fact]
    public void AnImportedListKeepsItsSourceOnExport()
    {
        var list = new ModList
        {
            Id = Guid.NewGuid(),
            Name = "From Dave",
            Origin = ModListOrigin.Imported,
            Source = "Dave",
            CreatedAt = Timestamp,
            UpdatedAt = Timestamp,
        };

        Assert.Equal("Dave", ModListFile.Read(ModListFile.Write(list)).List!.Source);
    }

    [Fact]
    public void TheFileNameIsTheSourceWhenNobodySignedIt()
    {
        var read = ModListFile.Read(ModListFile.Write(List()), fallbackSource: "daves-server");

        Assert.Equal("daves-server", read.List!.Source);
    }

    [Fact]
    public void SomebodyElsesSnapshotIsNotImportedAsASnapshot()
    {
        var read = ModListFile.Read(ModListFile.Write(List(isSnapshot: true)));

        Assert.False(read.List!.IsSnapshot);
    }

    [Fact]
    public void AKeptIdMeansARevisionUpdatesRatherThanDuplicates()
    {
        var list = List(entries: [Entry("SAIN", 2426)]);
        var first = ModListFile.Read(ModListFile.Write(list)).List!;

        list.Revision = 4;
        list.Entries.Add(Entry("Realism", 1263));
        var second = ModListFile.Read(ModListFile.Write(list)).List!;

        Assert.Equal(first.Id, second.Id);
        Assert.Equal(4, second.Revision);

        var store = new ModListStore(Path.Combine(Path.GetTempPath(), $"TCFMMImport_{Guid.NewGuid()}.json"));
        store.Add(first);
        store.Add(second);

        Assert.Single(store.Load().Lists);
        Assert.Equal(4, store.Find(first.Id)!.Revision);

        File.Delete(store.FilePath);
    }

    [Fact]
    public void AFileFromANewerAppIsRefused()
    {
        var json = ModListFile.Write(List()).Replace("\"SchemaVersion\": 1", "\"SchemaVersion\": 99");

        var read = ModListFile.Read(json);

        Assert.False(read.Succeeded);
        Assert.Equal(new ModListFileFailure(ModListFileProblem.NewerVersion, SchemaVersion: 99), read.Failure);
    }

    [Fact]
    public void RubbishIsRefusedRatherThanThrown()
    {
        var rubbish = ModListFile.Read("{ not json").Failure!;
        Assert.Equal(ModListFileProblem.NotReadable, rubbish.Problem);
        Assert.False(string.IsNullOrWhiteSpace(rubbish.Detail));

        Assert.Equal(ModListFileProblem.Empty, ModListFile.Read("   ").Failure!.Problem);
        Assert.Equal(ModListFileProblem.NoList, ModListFile.Read("{}").Failure!.Problem);
    }

    [Fact]
    public void AListWithNoNameIsRefused()
    {
        var json = ModListFile.Write(List()).Replace("\"Name\": \"Fika night\"", "\"Name\": \"\"");

        Assert.Equal(ModListFileProblem.NoName, ModListFile.Read(json).Failure!.Problem);
    }

    [Fact]
    public void AListWithNoIdIsRefused()
    {
        var list = List();
        var json = ModListFile.Write(list).Replace(list.Id.ToString(), Guid.Empty.ToString());

        Assert.Equal(ModListFileProblem.NoId, ModListFile.Read(json).Failure!.Problem);
    }

    [Fact]
    public void BlankEntriesAreDroppedRatherThanCarriedThrough()
    {
        var list = List(entries: [Entry("SAIN", 2426), Entry("   ")]);

        Assert.Equal("SAIN", Assert.Single(ModListFile.Read(ModListFile.Write(list)).List!.Entries).Name);
    }

    [Fact]
    public void TheSuggestedFileNameIsSafeOnWindows()
    {
        var list = List();
        list.Name = "Dave's list: 3/11";

        var name = ModListFile.SuggestedFileName(list);

        Assert.EndsWith(ModListFile.Extension, name);
        Assert.DoesNotContain(':', name);
        Assert.DoesNotContain('/', name);
    }

    [Fact]
    public void SavingAndLoadingUsesTheSameShape()
    {
        var path = Path.Combine(Path.GetTempPath(), $"TCFMMFile_{Guid.NewGuid()}{ModListFile.Extension}");
        var list = List(entries: [Entry("SAIN", 2426, 55, "3.2.0")]);

        try
        {
            ModListFile.Save(list, path, "Dave");
            var read = ModListFile.Load(path);

            Assert.True(read.Succeeded);
            Assert.Equal(list.Id, read.List!.Id);
            Assert.Equal("Dave", read.List.Source);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void AMissingFileIsRefusedRatherThanThrown()
    {
        var read = ModListFile.Load(Path.Combine(Path.GetTempPath(), $"nope_{Guid.NewGuid()}{ModListFile.Extension}"));

        Assert.False(read.Succeeded);
        Assert.Equal(ModListFileProblem.CouldNotOpen, read.Failure!.Problem);
        Assert.False(string.IsNullOrWhiteSpace(read.Failure.Detail));
    }

    // ---- OPEN-103 S19: the same mod on a list twice ----

    [Theory]
    [InlineData(ModListOrigin.Imported)]
    [InlineData(ModListOrigin.Server)]
    public void AModOnTheListTwiceIsReadOnce_TheFirstOne(ModListOrigin origin)
    {
        var list = List(entries:
        [
            Entry("SAIN", 791, version: "1.0.0"),
            Entry("Big Brain", 902),
            Entry("SAIN again", 791, version: "2.0.0"),
            Entry(" hand made "),
            Entry("Hand Made"),
        ]);

        var read = ModListFile.Read(ModListFile.Write(list), "x", origin).List!;

        Assert.Equal(["SAIN", "Big Brain", " hand made "], read.Entries.Select(e => e.Name));
        Assert.Equal("1.0.0", read.Entries[0].Version);
    }

    [Fact]
    public void AnAddonAndAModWithTheSameNumberAreBothRead()
    {
        var list = List(entries: [Entry("A mod", 116), new ModListEntry { Name = "An addon", ModId = 116, IsAddon = true }]);

        Assert.Equal(2, ModListFile.Read(ModListFile.Write(list), "x").List!.Entries.Count);
    }
}
