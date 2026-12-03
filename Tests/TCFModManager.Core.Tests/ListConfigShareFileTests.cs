using System.Text.Json;
using System.Text.Json.Serialization;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

public class ListConfigShareFileTests : IDisposable
{
    private static readonly JsonSerializerOptions Compare = new() { Converters = { new JsonStringEnumConverter() } };

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "TCFModManagerListConfigShare_" + Guid.NewGuid());

    public ListConfigShareFileTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private static List<ListConfigFile> Configs() =>
    [
        new()
        {
            Root = ListConfigRoot.BepInExConfig, Path = "me.sol.sain.cfg", Format = ListConfigFormat.Cfg,
            Offer = ListConfigOffer.Changed, ModVersion = "4.1.0",
            Values = [new ListConfigValue { Section = "SAIN Editor", Key = "Open Editor", Value = "false" }],
        },
        new()
        {
            Root = ListConfigRoot.ServerMod, Folder = "Solarint-SAIN-ServerMod", Path = "CoreOverrides.json",
            Format = ListConfigFormat.Json, Offer = ListConfigOffer.Whole, ModVersion = "4.1.0",
            Content = "{\n  // tuned for the group\n  \"SCAV_GROUPS_TOGETHER\": true\n}\n",
        },
        new()
        {
            Root = ListConfigRoot.ServerMod, Folder = "[SVM] Server Value Modifier", Path = "Loader/loader.json",
            Format = ListConfigFormat.Json, Offer = ListConfigOffer.Changed,
            Values = [new ListConfigValue { Key = "CurrentlySelectedPreset", Value = "\"custom_V2\"" }],
        },
    ];

    private static ModList List(List<ListConfigFile>? configs, ModListEntryScope? scope = null) => new()
    {
        Id = Guid.NewGuid(),
        Name = "Configs travel",
        CreatedAt = DateTimeOffset.UnixEpoch,
        Entries =
        {
            new ModListEntry { Name = "SAIN", ModId = 1, Version = "4.1.0", Scope = scope, Configs = configs },
            new ModListEntry { Name = "UI Fixes", ModId = 3, Version = "5.0.0" },
        },
    };

    private static string Json(object? value) => JsonSerializer.Serialize(value, Compare);

    [Fact]
    public void ConfigsSurviveAnExportAndImport()
    {
        var imported = ModListFile.Read(ModListFile.Write(List(Configs())));

        Assert.True(imported.Succeeded);
        Assert.Equal(Json(Configs()), Json(imported.List!.Entries[0].Configs));
        Assert.Null(imported.List.Entries[1].Configs);
    }

    [Fact]
    public void ConfigsSurviveTheStore()
    {
        var store = new ModListStore(Path.Combine(_directory, "modLists.json"));
        var list = List(Configs());
        var data = store.Load();
        data.Lists.Add(list);
        store.Save(data);

        var loaded = new ModListStore(store.FilePath).Find(list.Id);

        Assert.Equal(Json(Configs()), Json(loaded!.Entries[0].Configs));
    }

    [Fact]
    public void ConfigsDoNotRaiseTheSchema()
    {
        Assert.Equal(ModListFile.BaseSchemaVersion, ModListFile.SchemaVersionFor(List(Configs())));
        Assert.Equal(ModListFile.HeadlessSchemaVersion,
            ModListFile.SchemaVersionFor(List(Configs(), ModListEntryScope.Client | ModListEntryScope.Headless)));
    }

    [Fact]
    public void AListWithoutConfigsWritesNoConfigs()
    {
        Assert.DoesNotContain("\"Configs\"", ModListFile.Write(List(null)));
    }

    [Fact]
    public void AReaderThatDoesNotKnowConfigsStillReadsEveryEntry()
    {
        var old = JsonSerializer.Deserialize<OldDocument>(ModListFile.Write(List(Configs())))!;

        Assert.Equal(["SAIN", "UI Fixes"], old.List!.Entries.Select(e => e.Name));
        Assert.Equal([1, 3], old.List.Entries.Select(e => e.ModId));
    }

    [Fact]
    public void AListWithoutConfigsReadsWithNoConfigs()
    {
        var imported = ModListFile.Read(ModListFile.Write(List(null)));

        Assert.True(imported.Succeeded);
        Assert.All(imported.List!.Entries, e => Assert.Null(e.Configs));
    }

    [Fact]
    public void RebuildingAnEntryKeepsItsConfigs()
    {
        var list = List(Configs(), ModListEntryScope.Client);
        var data = new ModListData { Lists = { list } };
        var store = new ModListStore(Path.Combine(_directory, "old.json"));
        store.Save(data);

        var stored = File.ReadAllText(store.FilePath);
        File.WriteAllText(store.FilePath, System.Text.RegularExpressions.Regex.Replace(stored, "\"SchemaVersion\"\\s*:\\s*\\d+", "\"SchemaVersion\": 0"));

        var entry = new ModListStore(store.FilePath).Find(list.Id)!.Entries[0];

        Assert.Equal(ModListEntryScope.Client | ModListEntryScope.Headless, entry.EffectiveScope);
        Assert.Equal(Json(Configs()), Json(entry.Configs));
    }

    private sealed class OldDocument
    {
        public int SchemaVersion { get; set; }

        public OldList? List { get; set; }
    }

    private sealed class OldList
    {
        public List<OldEntry> Entries { get; set; } = [];
    }

    private sealed class OldEntry
    {
        public string Name { get; set; } = "";

        public int? ModId { get; set; }

        public string? Version { get; set; }
    }
}
