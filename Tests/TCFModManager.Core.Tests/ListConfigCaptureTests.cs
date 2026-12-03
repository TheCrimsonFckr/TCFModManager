using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

public class ListConfigCaptureTests : IDisposable
{
    private const string Cfg = """
        ## Settings file was created by plugin Test Plugin v1.0.0
        ## Plugin GUID: com.test.plugin

        [General]

        ## Turns it on.
        # Setting type: Boolean
        # Default value: true
        Enabled = false

        ## Opens the window.
        # Setting type: KeyboardShortcut
        # Default value: F1
        Toggle Key = F2

        ## Where to send reports.
        # Setting type: String
        # Default value:
        Report Address = https://example.com/report

        ## How many.
        # Setting type: Int32
        # Default value: 5
        Count = 5
        """;

    private const string ShippedJson = """
        {
          // shipped
          "a": 1,
          "b": { "c": "x" },
          "d": [1, 2]
        }
        """;

    private const string EditedJson = """
        {
          // shipped
          "a": 2,
          "b": { "c": "x" },
          "d": [1, 2, 3],
          "e": 5
        }
        """;

    private readonly string _root;
    private readonly string _install;
    private readonly ConfigBaselineStore _baselines;
    private readonly InstalledMod _client;
    private readonly InstalledMod _server;
    private readonly ModListEntry _entry = new() { Name = "Test", ModId = 42, Version = "1.0.0", Folders = ["testmod"] };

    public ListConfigCaptureTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "TCFModManagerListConfigs_" + Guid.NewGuid());
        _install = Path.Combine(_root, "install");
        Directory.CreateDirectory(Path.Combine(_install, "BepInEx", "config"));
        Directory.CreateDirectory(Path.Combine(_install, "user", "mods", "TestMod"));
        _baselines = new ConfigBaselineStore(Path.Combine(_root, "baselines"));

        _client = new InstalledMod
        {
            Name = "TestPlugin",
            Target = InstalledModTarget.Client,
            FolderPath = Path.Combine(_install, "BepInEx", "plugins", "TestPlugin"),
            Version = "1.0.0",
        };

        _server = new InstalledMod
        {
            Name = "TestMod",
            Target = InstalledModTarget.Server,
            FolderPath = Path.Combine(_install, "user", "mods", "TestMod"),
            Version = "1.0.0",
        };
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private ModConfigEntry CfgEntry(string text, string name = "com.test.plugin.cfg")
    {
        var path = Path.Combine(_install, "BepInEx", "config", name);
        File.WriteAllText(path, text);
        return new ModConfigEntry
        {
            FullPath = path,
            DisplayPath = $"BepInEx/config/{name}",
            FileName = name,
            Format = ModConfigFormat.BepInExCfg,
            Source = ModConfigSource.Client,
            ModName = _client.Name,
        };
    }

    private ModConfigEntry JsonEntry(string text, string name = "config.json", bool captureBaseline = false, string? edited = null)
    {
        var path = Path.Combine(_server.FolderPath, name);
        File.WriteAllText(path, text);

        if (captureBaseline)
        {
            _baselines.Capture(_install, 42, false, "1.0.0", [$"user/mods/TestMod/{name}"]);
            if (edited is not null) File.WriteAllText(path, edited);
        }

        return new ModConfigEntry
        {
            FullPath = path,
            DisplayPath = $"user/mods/TestMod/{name}",
            FileName = name,
            Format = ModConfigFormat.Json,
            Source = ModConfigSource.Server,
            ModName = _server.Name,
        };
    }

    private ListConfigCaptureResult Capture(ListConfigOffer offer, params ModConfigEntry[] configs) =>
        ListConfigCapture.Capture(_install, _entry, [_client, _server], configs, offer, _baselines);

    [Fact]
    public void ChangedCfgTakesOnlyValuesOffTheirDefault()
    {
        var file = Assert.Single(Capture(ListConfigOffer.Changed, CfgEntry(Cfg)).Files);

        Assert.Equal(ListConfigRoot.BepInExConfig, file.File.Root);
        Assert.Null(file.File.Folder);
        Assert.Equal("com.test.plugin.cfg", file.File.Path);
        Assert.Equal(ListConfigFormat.Cfg, file.File.Format);
        Assert.Equal(ListConfigOffer.Changed, file.File.Offer);
        Assert.Equal("1.0.0", file.File.ModVersion);
        Assert.Null(file.File.Content);
        Assert.Equal(["Enabled", "Toggle Key", "Report Address"], file.Values.Select(v => v.Value.Key));
        Assert.All(file.Values, v => Assert.Equal("General", v.Value.Section));
        Assert.Equal("false", file.Values[0].Value.Value);
    }

    [Fact]
    public void KeybindsArePersonalAndAddressesLookSecret()
    {
        var file = Assert.Single(Capture(ListConfigOffer.Changed, CfgEntry(Cfg)).Files);
        var byKey = file.Values.ToDictionary(v => v.Value.Key);

        Assert.False(byKey["Enabled"].IsPersonal);
        Assert.False(byKey["Enabled"].LooksSecret);
        Assert.True(byKey["Toggle Key"].IsPersonal);
        Assert.True(byKey["Report Address"].LooksSecret);
    }

    [Fact]
    public void TheDefaultSelectionLeavesPersonalAndSecretValuesOut()
    {
        var kept = Assert.Single(Capture(ListConfigOffer.Changed, CfgEntry(Cfg)).Files).KeepDefaults();

        Assert.NotNull(kept);
        Assert.Equal(["Enabled"], kept!.Values!.Select(v => v.Key));
    }

    [Fact]
    public void KeepingNothingDropsTheFile()
    {
        var file = Assert.Single(Capture(ListConfigOffer.Changed, CfgEntry(Cfg)).Files);

        Assert.Null(file.Keep([]));
    }

    [Fact]
    public void ChangedJsonDiffsAgainstTheShippedCopy()
    {
        var file = Assert.Single(Capture(ListConfigOffer.Changed, JsonEntry(ShippedJson, captureBaseline: true, edited: EditedJson)).Files);

        Assert.Equal(ListConfigRoot.ServerMod, file.File.Root);
        Assert.Equal("TestMod", file.File.Folder);
        Assert.Equal("config.json", file.File.Path);
        Assert.Equal(ListConfigFormat.Json, file.File.Format);
        Assert.Equal(ListConfigOffer.Changed, file.File.Offer);
        Assert.Equal(new Dictionary<string, string> { ["a"] = "2", ["d"] = "[1, 2, 3]" },
            file.Values.ToDictionary(v => v.Value.Key, v => v.Value.Value));
    }

    [Fact]
    public void JsonWithNoShippedCopyGoesWhole()
    {
        var result = Capture(ListConfigOffer.Changed, JsonEntry(EditedJson));

        var file = Assert.Single(result.Files);
        Assert.Equal(ListConfigOffer.Whole, file.File.Offer);
        Assert.Equal(EditedJson, file.File.Content);
        Assert.Null(file.File.Values);
        Assert.Equal(ListConfigCaptureNoteKind.SentWhole, Assert.Single(result.Notes).Kind);
    }

    [Fact]
    public void AnUnchangedFileIsANoteNotAFile()
    {
        var result = Capture(ListConfigOffer.Changed, JsonEntry(ShippedJson, captureBaseline: true));

        Assert.Empty(result.Files);
        Assert.Equal(ListConfigCaptureNoteKind.NothingChanged, Assert.Single(result.Notes).Kind);
    }

    [Fact]
    public void WholeCarriesTheTextWithoutItsBom()
    {
        var entry = CfgEntry(Cfg);
        File.WriteAllBytes(entry.FullPath, [0xEF, 0xBB, 0xBF, .. System.Text.Encoding.UTF8.GetBytes(Cfg)]);

        var file = Assert.Single(Capture(ListConfigOffer.Whole, entry).Files);

        Assert.Equal(Cfg, file.File.Content);
        Assert.Empty(file.Values);
        Assert.True(file.ContentLooksSecret);
    }

    [Fact]
    public void AWholeFileOverTheLimitIsRefused()
    {
        var big = "{ \"a\": \"" + new string('x', ListConfigCapture.MaxFileBytes) + "\" }";

        var result = Capture(ListConfigOffer.Whole, JsonEntry(big));

        Assert.Empty(result.Files);
        Assert.Equal(ListConfigCaptureNoteKind.TooLarge, Assert.Single(result.Notes).Kind);
    }

    [Fact]
    public void Json5IsNotCarried()
    {
        var result = Capture(ListConfigOffer.Whole, JsonEntry("{ a: 1 }", "config.json5"));

        Assert.Empty(result.Files);
        Assert.Equal(ListConfigCaptureNoteKind.NotAllowed, Assert.Single(result.Notes).Kind);
    }

    [Fact]
    public void ConfigsOfOtherModsAreLeftAlone()
    {
        var other = CfgEntry(Cfg) with { ModName = "SomeoneElse" };

        Assert.Empty(Capture(ListConfigOffer.Whole, other).Files);
    }

    [Fact]
    public void AServerModsUserDataGoesAsWholeDocuments()
    {
        var presets = Path.Combine(_server.FolderPath, "Presets", "Mine");
        Directory.CreateDirectory(presets);
        File.WriteAllText(Path.Combine(presets, "GlobalSettings.json"), "{ \"a\": 1 }");
        File.WriteAllText(Path.Combine(presets, "notes.txt"), "not a config");
        var options = new Dictionary<string, ModConfigOptions> { ["testmod"] = new() { UserData = ["Presets"] } };

        var result = ListConfigCapture.Capture(_install, _entry, [_client, _server], [], ListConfigOffer.Changed, _baselines, options);

        var file = Assert.Single(result.Files).File;
        Assert.True(file.IsDocument);
        Assert.Equal(ListConfigOffer.Whole, file.Offer);
        Assert.Equal(ListConfigRoot.ServerMod, file.Root);
        Assert.Equal("TestMod", file.Folder);
        Assert.Equal("Presets/Mine/GlobalSettings.json", file.Path);
        Assert.Equal("{ \"a\": 1 }", file.Content);
        Assert.Equal(ListConfigCaptureNoteKind.NotAllowed, Assert.Single(result.Notes).Kind);
    }

    [Fact]
    public void DocumentsDoNotDecideTheOfferShown()
    {
        ListConfigFile[] configs =
        [
            new() { Root = ListConfigRoot.ServerMod, Folder = "M", Path = "Presets/a.json", Format = ListConfigFormat.Json, Offer = ListConfigOffer.Whole, IsDocument = true, Content = "{}" },
            new() { Root = ListConfigRoot.ServerMod, Folder = "M", Path = "config.json", Format = ListConfigFormat.Json, Offer = ListConfigOffer.Changed, Values = [] },
        ];

        Assert.Equal(ListConfigOffer.Changed, ListConfigCapture.OfferOf(configs));
    }

    [Fact]
    public void TheListLimitCountsOnlyEntriesWithConfigs()
    {
        var withConfigs = new ModListEntry
        {
            Name = "A",
            Configs =
            [
                new ListConfigFile
                {
                    Root = ListConfigRoot.BepInExConfig,
                    Path = "a.cfg",
                    Format = ListConfigFormat.Cfg,
                    Offer = ListConfigOffer.Whole,
                    Content = new string('x', ListConfigCapture.MaxListBytes),
                },
            ],
        };

        Assert.Equal(2, ListConfigCapture.SizeOf([new ModListEntry { Name = "B" }]));
        Assert.True(ListConfigCapture.FitsList([new ModListEntry { Name = "B" }]));
        Assert.False(ListConfigCapture.FitsList([withConfigs]));
    }
}
