using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

[Collection(ConfigBackupFolder.Name)]
public class ListConfigApplierTests : IDisposable
{
    private const string UserCfg = """
        ## Settings file was created by plugin Test Plugin v1.0.0
        ## Plugin GUID: com.test.plugin

        [General]

        ## Turns it on.
        # Setting type: Boolean
        # Default value: true
        Enabled = true

        ## How many.
        # Setting type: Int32
        # Default value: 5
        Count = 7

        ## Opens the window.
        # Setting type: KeyboardShortcut
        # Default value: F1
        Toggle Key = F3
        """;

    private const string UserJson = """
        {
          // how many bots
          "a": 1,
          "b": { "c": "x" }
        }
        """;

    // Its own second, so the copies this class makes are only ever its own.
    private static readonly DateTimeOffset At = new(2001, 2, 3, 4, 5, 6, TimeSpan.Zero);

    private const ModListEntryScope Player = ModListEntryScope.Client;

    private readonly string _root;
    private readonly string _install;
    private readonly string _cfgPath;
    private readonly string _jsonPath;
    private readonly string _originals;
    private readonly ConfigBaselineStore _baselines;
    private readonly List<InstalledMod> _installed;
    private readonly ListConfigListState _state = new() { ListId = Guid.NewGuid() };

    public ListConfigApplierTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "TCFModManagerListConfigApply_" + Guid.NewGuid());
        _install = Path.Combine(_root, "install");
        _originals = Path.Combine(_root, "originals");
        _baselines = new ConfigBaselineStore(Path.Combine(_root, "baselines"));

        var config = Path.Combine(_install, "BepInEx", "config");
        var serverMod = Path.Combine(_install, "SPT_Runtime", "user", "mods", "TestMod");
        Directory.CreateDirectory(config);
        Directory.CreateDirectory(serverMod);

        _cfgPath = Path.Combine(config, "com.test.plugin.cfg");
        _jsonPath = Path.Combine(serverMod, "config.json");
        File.WriteAllText(_cfgPath, UserCfg);
        File.WriteAllText(_jsonPath, UserJson);

        _installed =
        [
            new InstalledMod
            {
                Name = "TestPlugin",
                Target = InstalledModTarget.Client,
                FolderPath = Path.Combine(_install, "BepInEx", "plugins", "TestPlugin"),
                Version = "1.0.0",
            },
            new InstalledMod
            {
                Name = "TestMod",
                Target = InstalledModTarget.Server,
                FolderPath = serverMod,
                Version = "1.0.0",
            },
        ];
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);

        if (!Directory.Exists(ModConfigStore.BackupDirectory)) return;
        foreach (var copies in Directory.GetDirectories(ModConfigStore.BackupDirectory, $"{At.ToLocalTime():yyyyMMdd-HHmmss}*"))
            Directory.Delete(copies, recursive: true);
    }

    private static ListConfigFile ChangedCfg(params (string Key, string Value)[] values) => new()
    {
        Root = ListConfigRoot.BepInExConfig,
        Path = "com.test.plugin.cfg",
        Format = ListConfigFormat.Cfg,
        Offer = ListConfigOffer.Changed,
        ModVersion = "1.0.0",
        Values = values.Select(v => new ListConfigValue { Section = "General", Key = v.Key, Value = v.Value }).ToList(),
    };

    private static ListConfigFile WholeCfg(string content, string version = "1.0.0", string path = "com.test.plugin.cfg") => new()
    {
        Root = ListConfigRoot.BepInExConfig,
        Path = path,
        Format = ListConfigFormat.Cfg,
        Offer = ListConfigOffer.Whole,
        ModVersion = version,
        Content = content,
    };

    private static ListConfigFile ChangedJson(params (string Key, string Value)[] values) => new()
    {
        Root = ListConfigRoot.ServerMod,
        Folder = "TestMod",
        Path = "config.json",
        Format = ListConfigFormat.Json,
        Offer = ListConfigOffer.Changed,
        ModVersion = "1.0.0",
        Values = values.Select(v => new ListConfigValue { Key = v.Key, Value = v.Value }).ToList(),
    };

    private static ModList List(ModListEntryScope? scope, params ListConfigFile[] configs) => new()
    {
        Id = Guid.NewGuid(),
        Name = "Test",
        CreatedAt = DateTimeOffset.UnixEpoch,
        Entries =
        {
            new ModListEntry
            {
                Name = "Test", ModId = 42, Version = "1.0.0", Folders = ["testplugin", "testmod"], Scope = scope, Configs = [.. configs],
            },
        },
    };

    private ListConfigPlan Plan(ModList list, ModListEntryScope machine = Player) =>
        ListConfigApplier.Plan(_install, list, _state, machine, _installed, _baselines);

    private ListConfigApplyResult Run(ModList list, ModListEntryScope machine = Player) =>
        ListConfigApplier.Apply(_install, Plan(list, machine), _state, _originals, DateTimeOffset.UtcNow);

    private static Dictionary<string, string> CfgValues(string path) =>
        BepInExConfigFile.Parse(File.ReadAllText(path)).Settings.ToDictionary(s => s.Key, s => s.Value);

    private void UserSets(string key, string value)
    {
        var parsed = BepInExConfigFile.Parse(File.ReadAllText(_cfgPath));
        parsed.Settings.Single(s => s.Key == key).Value = value;
        File.WriteAllText(_cfgPath, parsed.ToText());
    }

    [Fact]
    public void MergeOfChangedValuesSetsOnlyThose()
    {
        Run(List(null, ChangedCfg(("Enabled", "false"))));

        Assert.Equal(new Dictionary<string, string> { ["Enabled"] = "false", ["Count"] = "7", ["Toggle Key"] = "F3" }, CfgValues(_cfgPath));
    }

    [Fact]
    public void WholeOfChangedValuesIsTheDefaultsPlusTheHostsChanges()
    {
        _state.Take = ListConfigTake.Whole;

        Run(List(null, ChangedCfg(("Enabled", "false"))));

        Assert.Equal(new Dictionary<string, string> { ["Enabled"] = "false", ["Count"] = "5", ["Toggle Key"] = "F1" }, CfgValues(_cfgPath));
    }

    [Fact]
    public void WholeOfAWholeFileReplacesIt()
    {
        _state.Take = ListConfigTake.Whole;
        var host = UserCfg.Replace("Count = 7", "Count = 9").Replace("Enabled = true", "Enabled = false");

        Run(List(null, WholeCfg(host)));

        Assert.Equal(host, File.ReadAllText(_cfgPath));
    }

    [Fact]
    public void MergeOfAWholeFileSetsOnlyWhatTheHostChangedFromTheDefaults()
    {
        File.WriteAllText(_cfgPath, UserCfg.Replace("Enabled = true", "Enabled = false"));
        var host = UserCfg.Replace("Count = 7", "Count = 9").Replace("Toggle Key = F3", "Toggle Key = F1");

        Run(List(null, WholeCfg(host)));

        Assert.Equal(new Dictionary<string, string> { ["Enabled"] = "false", ["Count"] = "9", ["Toggle Key"] = "F3" }, CfgValues(_cfgPath));
    }

    [Fact]
    public void MergeOfAWholeFileLeavesTheUsersKeybinds()
    {
        var host = UserCfg.Replace("Count = 7", "Count = 9").Replace("Toggle Key = F3", "Toggle Key = F5");

        Run(List(null, WholeCfg(host)));

        Assert.Equal("9", CfgValues(_cfgPath)["Count"]);
        Assert.Equal("F3", CfgValues(_cfgPath)["Toggle Key"]);
    }

    private static ListConfigFile WholeJson(string content) => new()
    {
        Root = ListConfigRoot.ServerMod,
        Folder = "TestMod",
        Path = "config.json",
        Format = ListConfigFormat.Json,
        Offer = ListConfigOffer.Whole,
        ModVersion = "1.0.0",
        Content = content,
    };

    [Fact]
    public void MergeOfAWholeJsonSetsOnlyWhatDiffersFromTheShippedCopy()
    {
        _baselines.Capture(_install, 42, false, "1.0.0", ["SPT_Runtime/user/mods/TestMod/config.json"]);
        File.WriteAllText(_jsonPath, UserJson.Replace("\"c\": \"x\"", "\"c\": \"mine\""));

        Run(List(ModListEntryScope.Server | ModListEntryScope.Client, WholeJson(UserJson.Replace("\"a\": 1", "\"a\": 2"))));

        Assert.Equal(UserJson.Replace("\"a\": 1", "\"a\": 2").Replace("\"c\": \"x\"", "\"c\": \"mine\""), File.ReadAllText(_jsonPath));
    }

    [Fact]
    public void MergeOfAWholeJsonWithNoShippedCopySetsEveryValue()
    {
        File.WriteAllText(_jsonPath, UserJson.Replace("\"c\": \"x\"", "\"c\": \"mine\""));

        Run(List(ModListEntryScope.Server | ModListEntryScope.Client, WholeJson(UserJson.Replace("\"a\": 1", "\"a\": 2"))));

        Assert.Equal(UserJson.Replace("\"a\": 1", "\"a\": 2"), File.ReadAllText(_jsonPath));
    }

    [Fact]
    public void MergeKeepsAValueTheUserChangedAfterTheListSetIt()
    {
        Run(List(null, ChangedCfg(("Enabled", "false"))));
        UserSets("Enabled", "true");

        var plan = Plan(List(null, ChangedCfg(("Enabled", "false"), ("Count", "8"))));
        var action = Assert.Single(plan.Actions);
        Assert.Equal("true", action.KeptUsers["[General]Enabled"]);

        ListConfigApplier.Apply(_install, plan, _state, _originals, DateTimeOffset.UtcNow);

        Assert.Equal("true", CfgValues(_cfgPath)["Enabled"]);
        Assert.Equal("8", CfgValues(_cfgPath)["Count"]);
    }

    [Fact]
    public void AListChangingItsOwnValueStillReachesTheUser()
    {
        Run(List(null, ChangedCfg(("Enabled", "false"))));

        Run(List(null, ChangedCfg(("Enabled", "true"))));

        Assert.Equal("true", CfgValues(_cfgPath)["Enabled"]);
    }

    [Fact]
    public void UsingTheListsValuesLetsTheListWinNextTime()
    {
        Run(List(null, ChangedCfg(("Enabled", "false"))));
        UserSets("Enabled", "true");
        var list = List(null, ChangedCfg(("Enabled", "false")));

        ListConfigApplier.UseListsValues(Plan(list), _state, "mod/42");
        Run(list);

        Assert.Equal("false", CfgValues(_cfgPath)["Enabled"]);
    }

    [Fact]
    public void WholeTakesTheListsValueOverTheUsers()
    {
        Run(List(null, ChangedCfg(("Enabled", "false"))));
        UserSets("Enabled", "true");
        _state.Take = ListConfigTake.Whole;

        Run(List(null, ChangedCfg(("Enabled", "false"))));

        Assert.Equal("false", CfgValues(_cfgPath)["Enabled"]);
    }

    [Fact]
    public void APerModChoiceOverridesTheList()
    {
        _state.TakeForMod["mod/42"] = ListConfigTake.Whole;

        Run(List(null, ChangedCfg(("Enabled", "false"))));

        Assert.Equal("5", CfgValues(_cfgPath)["Count"]);
    }

    [Fact]
    public void AHeadlessIsNeverGivenConfigs()
    {
        var plan = Plan(List(null, ChangedCfg(("Enabled", "false"))), ModListEntryScope.Headless);

        Assert.Empty(plan.Actions);
        Assert.Equal(ListConfigNoteKind.NotForThisMachine, Assert.Single(plan.Notes).Kind);
    }

    [Fact]
    public void AServerOnlyModsConfigIsHeldOnAPlayer()
    {
        var plan = Plan(List(ModListEntryScope.Server, ChangedJson(("a", "2"))));

        Assert.Empty(plan.Actions);
        Assert.Equal(1, plan.HeldCount);
    }

    [Fact]
    public void AServerAndClientModsServerConfigIsAppliedOnAPlayer()
    {
        Run(List(ModListEntryScope.Server | ModListEntryScope.Client, ChangedJson(("a", "2"))));

        Assert.Equal(UserJson.Replace("\"a\": 1", "\"a\": 2"), File.ReadAllText(_jsonPath));
    }

    [Fact]
    public void NotTakingSkipsTheListOrTheMod()
    {
        _state.Taking = false;
        Assert.Equal(ListConfigNoteKind.NotTaking, Assert.Single(Plan(List(null, ChangedCfg(("Enabled", "false")))).Notes).Kind);

        _state.Taking = true;
        _state.NotTakingForMods.Add("mod/42");
        Assert.Equal(ListConfigNoteKind.NotTaking, Assert.Single(Plan(List(null, ChangedCfg(("Enabled", "false")))).Notes).Kind);
    }

    [Fact]
    public void AnotherVersionsWholeFileIsMergedInstead()
    {
        _state.Take = ListConfigTake.Whole;
        var host = UserCfg.Replace("Count = 7", "Count = 9") + "\n\n## Gone.\n# Setting type: Int32\n# Default value: 1\nOld = 2\n";

        var plan = Plan(List(null, WholeCfg(host, version: "0.9.0")));

        Assert.Contains(plan.Notes, n => n.Kind == ListConfigNoteKind.VersionDrift);
        var missing = Assert.Single(plan.Notes, n => n.Kind == ListConfigNoteKind.KeysMissing);
        Assert.Equal(["[General]Old"], missing.Keys!);

        ListConfigApplier.Apply(_install, plan, _state, _originals, DateTimeOffset.UtcNow);
        Assert.DoesNotContain("Old", File.ReadAllText(_cfgPath));
        Assert.Equal("9", CfgValues(_cfgPath)["Count"]);
    }

    [Fact]
    public void AModNotInstalledYetWaits()
    {
        _installed.Clear();

        Assert.Equal(ListConfigNoteKind.WaitsForInstall, Assert.Single(Plan(List(null, ChangedCfg(("Enabled", "false")))).Notes).Kind);
    }

    [Theory]
    [InlineData("../evil.cfg")]
    [InlineData("C:/Windows/evil.cfg")]
    [InlineData("evil.dll")]
    [InlineData("com.test.plugin.cfg:hidden")]
    public void APathThatClimbsOutOrIsNotAConfigIsRefused(string path)
    {
        var plan = Plan(List(null, WholeCfg(UserCfg, path: path)));

        Assert.Empty(plan.Actions);
        Assert.Equal(ListConfigNoteKind.Refused, Assert.Single(plan.Notes).Kind);
    }

    // --- OPEN-103 S9: files that belong to BepInEx or SPT -------------------------------------------

    private const string LoaderCfg = """
        [Preloader.Entrypoint]

        ## The assembly the loader starts from.
        # Setting type: String
        # Default value: UnityEngine.CoreModule.dll
        Assembly = UnityEngine.CoreModule.dll
        """;

    private string LoaderPath => Path.Combine(_install, "BepInEx", "config", "BepInEx.cfg");

    private static ListConfigFile ChangedLoader(string path) => new()
    {
        Root = ListConfigRoot.BepInExConfig,
        Path = path,
        Format = ListConfigFormat.Cfg,
        Offer = ListConfigOffer.Changed,
        ModVersion = "1.0.0",
        Values = [new ListConfigValue { Section = "Preloader.Entrypoint", Key = "Assembly", Value = "Nope.dll" }],
    };

    [Theory]
    [InlineData("BepInEx.cfg")]
    [InlineData("bepinex.CFG")]
    [InlineData("/BepInEx.cfg")]
    [InlineData("\\BepInEx.cfg ")]
    public void BepInExsOwnConfigIsRefused(string path)
    {
        File.WriteAllText(LoaderPath, LoaderCfg);
        _state.Take = ListConfigTake.Whole;

        foreach (var file in new[] { ChangedLoader(path), WholeCfg(LoaderCfg.Replace("= UnityEngine", "= Nope"), path: path) })
        {
            var plan = Plan(List(null, file));
            ListConfigApplier.Apply(_install, plan, _state, _originals, DateTimeOffset.UtcNow);

            Assert.Empty(plan.Actions);
            Assert.Equal(ListConfigNoteKind.Refused, Assert.Single(plan.Notes).Kind);
            Assert.Equal(LoaderCfg, File.ReadAllText(LoaderPath));
            Assert.Empty(_state.Files);
        }
    }

    [Fact]
    public void BepInExsOwnConfigIsNotCreatedEither()
    {
        Run(List(null, WholeCfg(LoaderCfg, path: "BepInEx.cfg")));

        Assert.False(File.Exists(LoaderPath));
    }

    [Fact]
    public void AFileInSptsOwnPluginFolderIsRefused()
    {
        var folder = Path.Combine(_install, "BepInEx", "plugins", "spt");
        _installed.Add(new InstalledMod { Name = "spt", Target = InstalledModTarget.Client, FolderPath = folder, Version = "1.0.0" });

        var plan = Plan(List(null, new ListConfigFile
        {
            Root = ListConfigRoot.Plugin, Folder = "spt", Path = "config.json", Format = ListConfigFormat.Json,
            Offer = ListConfigOffer.Whole, ModVersion = "1.0.0", Content = "{}",
        }));

        Assert.Empty(plan.Actions);
        Assert.Equal(ListConfigNoteKind.Refused, Assert.Single(plan.Notes).Kind);
    }

    [Fact]
    public void TheModsOwnConfigsAreStillApplied_BesideARefusedOne()
    {
        File.WriteAllText(LoaderPath, LoaderCfg);

        var result = Run(List(null, ChangedLoader("BepInEx.cfg"), ChangedCfg(("Count", "9")), ChangedJson(("a", "2"))));

        Assert.Equal(2, result.Written.Count);
        Assert.Equal("9", CfgValues(_cfgPath)["Count"]);
        Assert.Equal(LoaderCfg, File.ReadAllText(LoaderPath));
    }

    [Fact]
    public void AnOriginalAnOlderBuildReplacedCanStillBePutBack()
    {
        File.WriteAllText(LoaderPath, "replaced by a list");
        Directory.CreateDirectory(Path.Combine(_originals, "BepInEx", "config"));
        File.WriteAllText(Path.Combine(_originals, "BepInEx", "config", "BepInEx.cfg"), LoaderCfg);
        _state.Files.Add(new ListConfigFileState
        {
            Root = ListConfigRoot.BepInExConfig, Path = "BepInEx.cfg", ModKey = "mod:42",
            Target = "BepInEx/config/BepInEx.cfg", Original = "BepInEx/config/BepInEx.cfg",
        });

        Assert.Single(ListConfigApplier.RestoreOriginals(_install, _state, _originals, At).Restored);
        Assert.Equal(LoaderCfg, File.ReadAllText(LoaderPath));
    }

    [Fact]
    public void AFolderThatClimbsOutIsRefused()
    {
        var file = ChangedJson(("a", "2"));
        var climbing = new ListConfigFile
        {
            Root = file.Root, Folder = "../TestMod", Path = file.Path, Format = file.Format, Offer = file.Offer, Values = file.Values,
        };

        Assert.Equal(ListConfigNoteKind.Refused, Assert.Single(Plan(List(null, climbing)).Notes).Kind);
    }

    [Fact]
    public void TheOriginalIsKeptOnceAndNeverOverwritten()
    {
        Run(List(null, ChangedCfg(("Enabled", "false"))));
        Run(List(null, ChangedCfg(("Count", "11"))));

        var state = Assert.Single(_state.Files);
        Assert.Equal("BepInEx/config/com.test.plugin.cfg", state.Original);
        Assert.Equal(UserCfg, File.ReadAllText(Path.Combine(_originals, "BepInEx", "config", "com.test.plugin.cfg")));
    }

    [Fact]
    public void PuttingOriginalsBackRestoresTheFileAndStopsTaking()
    {
        Run(List(null, ChangedCfg(("Enabled", "false"))));

        var result = ListConfigApplier.RestoreOriginals(_install, _state, _originals, At);

        Assert.Equal(["BepInEx/config/com.test.plugin.cfg"], result.Restored);
        Assert.Equal(UserCfg, File.ReadAllText(_cfgPath));
        Assert.False(_state.Taking);
        Assert.Empty(_state.Files);
    }

    // A file where the folder of copies should go, so no copy can be made.
    private static IDisposable NoCopiesPossible()
    {
        var stamp = Path.Combine(ModConfigStore.BackupDirectory, $"{At.ToLocalTime():yyyyMMdd-HHmmss}");
        if (Directory.Exists(stamp)) Directory.Delete(stamp, recursive: true);
        Directory.CreateDirectory(ModConfigStore.BackupDirectory);
        File.WriteAllText(stamp, "in the way");
        return new Undo(() => File.Delete(stamp));
    }

    private sealed class Undo(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }

    [Fact]
    public void EditsMadeSinceAreCopiedBeforeTheOriginalGoesBack()
    {
        Run(List(null, ChangedCfg(("Enabled", "false"))));
        var edited = File.ReadAllText(_cfgPath) + "\n# mine " + _root;
        File.WriteAllText(_cfgPath, edited);

        var result = ListConfigApplier.RestoreOriginals(_install, _state, _originals, At);

        Assert.Equal(UserCfg, File.ReadAllText(_cfgPath));
        var copy = Assert.Single(result.Copies);
        Assert.Equal(edited, File.ReadAllText(copy));
        Assert.StartsWith(ModConfigStore.BackupDirectory, copy);
        Assert.EndsWith(Path.Combine("BepInEx", "config", "com.test.plugin.cfg"), copy);
    }

    [Fact]
    public void AFileTheListCreatedIsCopiedBeforeItIsRemoved()
    {
        var created = Path.Combine(_install, "BepInEx", "config", "com.test.other.cfg");
        Run(List(null, WholeCfg(UserCfg, path: "com.test.other.cfg")));
        File.WriteAllText(created, "mine " + _root);

        var result = ListConfigApplier.RestoreOriginals(_install, _state, _originals, At);

        Assert.False(File.Exists(created));
        Assert.Equal("mine " + _root, File.ReadAllText(Assert.Single(result.Copies)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WithNoCopyTheFileIsLeftAsItIs_AndCanBePutBackLater(bool createdByTheList)
    {
        var path = createdByTheList ? Path.Combine(_install, "BepInEx", "config", "com.test.other.cfg") : _cfgPath;
        Run(createdByTheList
            ? List(null, WholeCfg(UserCfg, path: "com.test.other.cfg"))
            : List(null, ChangedCfg(("Enabled", "false"))));
        File.WriteAllText(path, "mine");

        using (NoCopiesPossible())
        {
            var result = ListConfigApplier.RestoreOriginals(_install, _state, _originals, At);

            Assert.Empty(result.Restored);
            Assert.Single(result.Failed);
            Assert.Equal("mine", File.ReadAllText(path));
            Assert.Single(_state.Files);
        }

        Assert.Single(ListConfigApplier.RestoreOriginals(_install, _state, _originals, At).Restored);
        Assert.Empty(_state.Files);
    }

    [Fact]
    public void AFileThatIsAlreadyTheOriginalNeedsNoCopy()
    {
        Run(List(null, ChangedCfg(("Enabled", "false"))));
        File.WriteAllText(_cfgPath, UserCfg);

        var result = ListConfigApplier.RestoreOriginals(_install, _state, _originals, At);

        Assert.Single(result.Restored);
        Assert.Empty(result.Copies);
        Assert.Empty(_state.Files);
    }

    [Fact]
    public void AnOriginalWhoseFolderIsGoneIsNotPutInANewOne()
    {
        Run(List(null, ChangedJson(("a", "2"))));
        Directory.Delete(Path.GetDirectoryName(_jsonPath)!, recursive: true);

        var result = ListConfigApplier.RestoreOriginals(_install, _state, _originals, At);

        Assert.Single(result.Failed);
        Assert.False(Directory.Exists(Path.GetDirectoryName(_jsonPath)));
        Assert.Single(_state.Files);
    }

    [Fact]
    public void AListDoesNotChangeAFileItCouldNotCopyFirst()
    {
        using var blocked = NoCopiesPossible();

        var result = ListConfigApplier.Apply(_install, Plan(List(null, ChangedCfg(("Enabled", "false")))), _state, _originals, At);

        Assert.Empty(result.Written);
        Assert.Equal(ListConfigWriteFailure.OriginalNotKept, Assert.Single(result.Failed).Failure);
        Assert.Equal(UserCfg, File.ReadAllText(_cfgPath));
        Assert.Empty(Assert.Single(_state.Files).LastApplied);
    }

    [Fact]
    public void PuttingOneModsOriginalsBackStopsTakingForThatMod()
    {
        Run(List(null, ChangedCfg(("Enabled", "false"))));

        ListConfigApplier.RestoreOriginals(_install, _state, _originals, At, ["mod/42"]);

        Assert.True(_state.Taking);
        Assert.Contains("mod/42", _state.NotTakingForMods);
    }

    [Fact]
    public void AFileTheListCreatedIsRemovedWhenOriginalsGoBack()
    {
        var created = Path.Combine(_install, "BepInEx", "config", "com.test.other.cfg");

        Run(List(null, WholeCfg(UserCfg, path: "com.test.other.cfg")));
        Assert.True(File.Exists(created));

        ListConfigApplier.RestoreOriginals(_install, _state, _originals, At);

        Assert.False(File.Exists(created));
    }

    [Fact]
    public void ChangedValuesForAFileTheUserDoesNotHaveAreSkipped()
    {
        File.Delete(_cfgPath);

        var plan = Plan(List(null, ChangedCfg(("Enabled", "false"))));

        Assert.Empty(plan.Actions);
        Assert.Equal(ListConfigNoteKind.NoFileToMerge, Assert.Single(plan.Notes).Kind);
    }

    [Fact]
    public void JsonWholeWithNoShippedCopyMergesInstead()
    {
        _state.Take = ListConfigTake.Whole;

        var plan = Plan(List(ModListEntryScope.Server | ModListEntryScope.Client, ChangedJson(("a", "2"))));

        Assert.Contains(plan.Notes, n => n.Kind == ListConfigNoteKind.NoDefaults);
        ListConfigApplier.Apply(_install, plan, _state, _originals, DateTimeOffset.UtcNow);
        Assert.Equal(UserJson.Replace("\"a\": 1", "\"a\": 2"), File.ReadAllText(_jsonPath));
    }

    [Fact]
    public void JsonWholeOfChangedValuesStartsFromTheShippedCopy()
    {
        _baselines.Capture(_install, 42, false, "1.0.0", ["SPT_Runtime/user/mods/TestMod/config.json"]);
        File.WriteAllText(_jsonPath, UserJson.Replace("\"c\": \"x\"", "\"c\": \"mine\""));
        _state.Take = ListConfigTake.Whole;

        Run(List(ModListEntryScope.Server | ModListEntryScope.Client, ChangedJson(("a", "2"))));

        Assert.Equal(UserJson.Replace("\"a\": 1", "\"a\": 2"), File.ReadAllText(_jsonPath));
    }

    private static ListConfigFile Document(string content) => new()
    {
        Root = ListConfigRoot.ServerMod,
        Folder = "TestMod",
        Path = "Presets/Group/GlobalSettings.json",
        Format = ListConfigFormat.Json,
        Offer = ListConfigOffer.Whole,
        ModVersion = "1.0.0",
        IsDocument = true,
        Content = content,
    };

    private string DocumentPath => Path.Combine(_install, "SPT_Runtime", "user", "mods", "TestMod", "Presets", "Group", "GlobalSettings.json");

    [Fact]
    public void ADocumentTheUserDoesNotHaveIsCreated()
    {
        Run(List(ModListEntryScope.Server | ModListEntryScope.Client, Document("{ \"a\": 1 }")));

        Assert.Equal("{ \"a\": 1 }", File.ReadAllText(DocumentPath));
    }

    [Fact]
    public void MergeLeavesADocumentTheUserAlreadyHas()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(DocumentPath)!);
        File.WriteAllText(DocumentPath, "{ \"mine\": true }");

        var plan = Plan(List(ModListEntryScope.Server | ModListEntryScope.Client, Document("{ \"a\": 1 }")));

        Assert.Empty(plan.Actions);
        Assert.Equal(ListConfigNoteKind.DocumentKept, Assert.Single(plan.Notes).Kind);
    }

    [Fact]
    public void WholeReplacesADocumentTheUserAlreadyHas()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(DocumentPath)!);
        File.WriteAllText(DocumentPath, "{ \"mine\": true }");
        _state.Take = ListConfigTake.Whole;

        Run(List(ModListEntryScope.Server | ModListEntryScope.Client, Document("{ \"a\": 1 }")));

        Assert.Equal("{ \"a\": 1 }", File.ReadAllText(DocumentPath));
    }

    [Fact]
    public void AServerOnlyModsDocumentIsHeld()
    {
        Assert.Equal(1, Plan(List(ModListEntryScope.Server, Document("{}"))).HeldCount);
    }

    [Fact]
    public void NothingIsWrittenWhenNothingChanges()
    {
        Run(List(null, ChangedCfg(("Enabled", "false"))));
        var before = File.GetLastWriteTimeUtc(_cfgPath);

        var result = Run(List(null, ChangedCfg(("Enabled", "false"))));

        Assert.Empty(result.Written);
        Assert.Equal(before, File.GetLastWriteTimeUtc(_cfgPath));
    }

    [Fact]
    public void ABomOnTheUsersFileIsKept()
    {
        File.WriteAllBytes(_cfgPath, [0xEF, 0xBB, 0xBF, .. System.Text.Encoding.UTF8.GetBytes(UserCfg)]);

        Run(List(null, ChangedCfg(("Enabled", "false"))));

        var bytes = File.ReadAllBytes(_cfgPath);
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
    }

    [Fact]
    public void AValueCarriedTwice_TheLastOneIsWritten()
    {
        Run(List(null, ChangedCfg(("Count", "60"), ("Count", "70"))));

        Assert.Equal("70", CfgValues(_cfgPath)["Count"]);
    }

    [Fact]
    public void NamesOf_AListWithTheSameModTwice_GivesTheFirstName()
    {
        var names = ListConfigListState.NamesOf(
        [
            new ModListEntry { Name = "SAIN", ModId = 791 },
            new ModListEntry { Name = "SAIN again", ModId = 791 },
            new ModListEntry { Name = "Hand made" },
            new ModListEntry { Name = "hand made" },
        ]);

        Assert.Equal(["Hand made", "SAIN"], names.Values.Order());
    }
}
