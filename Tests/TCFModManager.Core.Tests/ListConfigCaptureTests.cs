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
    private readonly InstalledMod _client;
    private readonly InstalledMod _server;

    public ListConfigCaptureTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "TCFModManagerListConfigs_" + Guid.NewGuid());
        _install = Path.Combine(_root, "install");
        Directory.CreateDirectory(Path.Combine(_install, "BepInEx", "config"));
        Directory.CreateDirectory(Path.Combine(_install, "user", "mods", "TestMod"));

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

    private ModConfigEntry JsonEntry(string text, string name = "config.json")
    {
        var path = Path.Combine(_server.FolderPath, name);
        File.WriteAllText(path, text);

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

    private ListConfigCaptureResult Capture(params ModConfigEntry[] configs) =>
        ListConfigCapture.Capture(_install, [_client, _server], configs);

    [Fact]
    public void ACfgGoesAsTheWholeFile()
    {
        var file = Assert.Single(Capture(CfgEntry(Cfg)).Files).File;

        Assert.Equal(ListConfigRoot.BepInExConfig, file.Root);
        Assert.Null(file.Folder);
        Assert.Equal("com.test.plugin.cfg", file.Path);
        Assert.Equal(ListConfigFormat.Cfg, file.Format);
        Assert.Equal(ListConfigOffer.Whole, file.Offer);
        Assert.Equal("1.0.0", file.ModVersion);
        Assert.Equal(Cfg, file.Content);
        Assert.Null(file.Values);
    }

    [Fact]
    public void AServerJsonGoesAsTheWholeFile()
    {
        var file = Assert.Single(Capture(JsonEntry(EditedJson)).Files).File;

        Assert.Equal(ListConfigRoot.ServerMod, file.Root);
        Assert.Equal("TestMod", file.Folder);
        Assert.Equal("config.json", file.Path);
        Assert.Equal(ListConfigFormat.Json, file.Format);
        Assert.Equal(ListConfigOffer.Whole, file.Offer);
        Assert.Equal(EditedJson, file.Content);
    }

    [Fact]
    public void AFileHoldingAnAddressLooksPrivate()
    {
        Assert.True(Assert.Single(Capture(CfgEntry(Cfg)).Files).ContentLooksSecret);
        Assert.False(Assert.Single(Capture(JsonEntry(EditedJson)).Files).ContentLooksSecret);
    }

    [Fact]
    public void HasAnyFindsAModsConfigOrItsUserData()
    {
        var cfg = CfgEntry(Cfg);

        Assert.True(ListConfigCapture.HasAny([_client], [cfg]));
        Assert.False(ListConfigCapture.HasAny([_server], [cfg]));

        Directory.CreateDirectory(Path.Combine(_server.FolderPath, "Presets"));
        var options = new Dictionary<string, ModConfigOptions> { ["testmod"] = new() { UserData = ["Presets"] } };
        Assert.True(ListConfigCapture.HasAny([_server], [], options));
    }

    [Fact]
    public void RefreshKeepsTheSameFilesWithTheirNewText()
    {
        var old = Assert.Single(Capture(CfgEntry(Cfg)).Files).File;
        var fresh = Capture(CfgEntry(Cfg.Replace("Count = 5", "Count = 6")), JsonEntry(EditedJson));

        var refreshed = Assert.Single(ListConfigCapture.Refresh([old], fresh));

        Assert.Contains("Count = 6", refreshed.Content);
    }

    [Fact]
    public void WholeCarriesTheTextWithoutItsBom()
    {
        var entry = CfgEntry(Cfg);
        File.WriteAllBytes(entry.FullPath, [0xEF, 0xBB, 0xBF, .. System.Text.Encoding.UTF8.GetBytes(Cfg)]);

        var file = Assert.Single(Capture(entry).Files);

        Assert.Equal(Cfg, file.File.Content);
        Assert.True(file.ContentLooksSecret);
    }

    [Fact]
    public void AWholeFileOverTheLimitIsRefused()
    {
        var big = "{ \"a\": \"" + new string('x', ListConfigCapture.MaxFileBytes) + "\" }";

        var result = Capture(JsonEntry(big));

        Assert.Empty(result.Files);
        Assert.Equal(ListConfigCaptureNoteKind.TooLarge, Assert.Single(result.Notes).Kind);
    }

    [Fact]
    public void Json5IsNotCarried()
    {
        var result = Capture(JsonEntry("{ a: 1 }", "config.json5"));

        Assert.Empty(result.Files);
        Assert.Equal(ListConfigCaptureNoteKind.NotAllowed, Assert.Single(result.Notes).Kind);
    }

    [Fact]
    public void ConfigsOfOtherModsAreLeftAlone()
    {
        var other = CfgEntry(Cfg) with { ModName = "SomeoneElse" };

        Assert.Empty(Capture(other).Files);
    }

    [Fact]
    public void AServerModsUserDataGoesAsWholeDocuments()
    {
        var presets = Path.Combine(_server.FolderPath, "Presets", "Mine");
        Directory.CreateDirectory(presets);
        File.WriteAllText(Path.Combine(presets, "GlobalSettings.json"), "{ \"a\": 1 }");
        File.WriteAllText(Path.Combine(presets, "notes.txt"), "not a config");
        var options = new Dictionary<string, ModConfigOptions> { ["testmod"] = new() { UserData = ["Presets"] } };

        var result = ListConfigCapture.Capture(_install, [_client, _server], [], options);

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
