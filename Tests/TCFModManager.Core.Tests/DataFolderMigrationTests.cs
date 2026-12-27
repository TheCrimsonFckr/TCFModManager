using System.Text.Json.Nodes;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

public class DataFolderMigrationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "tcfmm-names-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string Write(string relative, string content = "x")
    {
        var full = Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return full;
    }

    private bool Exists(string relative)
    {
        var full = Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
        var parent = Path.GetDirectoryName(full)!;
        return Directory.Exists(parent)
            && Directory.EnumerateFileSystemEntries(parent).Select(Path.GetFileName).Contains(Path.GetFileName(full), StringComparer.Ordinal);
    }

    [Fact]
    public void Old_names_take_the_new_ones_with_what_is_in_them()
    {
        Write("Staging/archive.zip");
        Write("data/config_updates.json", "updates");
        Write("data/installed-mods.json", "manifest");
        Write("data/backups/config_updates.json/20261126-080050-295.json");
        Write("data/config-backups/20261009-090949/a.cfg");
        Write("data/LegacyConfigs/20261108-103609_MoreBotsAPI/config.json");
        Write("data/ServerMap/servermap-key.txt");
        Write("data/mod_groups.before-resort-2026-11-21.json");
        Write("data/settings.json");

        DataFolderMigration.Run(_root, Path.Combine(_root, "data"));

        Assert.True(Exists("staging/archive.zip"));
        Assert.Equal("updates", File.ReadAllText(Path.Combine(_root, "data", "configUpdates.json")));
        Assert.Equal("manifest", File.ReadAllText(Path.Combine(_root, "data", "installedMods.json")));
        Assert.True(Exists("data/backups/configUpdates.json/20261126-080050-295.json"));
        Assert.True(Exists("data/configBackups/20261009-090949/a.cfg"));
        Assert.True(Exists("data/legacyConfigs/20261108-103609_MoreBotsAPI/config.json"));
        Assert.False(Exists("data/config_updates.json"));
        Assert.False(Exists("data/config-backups"));

        Assert.True(Exists("data/ServerMap/servermap-key.txt"));
        Assert.True(Exists("data/mod_groups.before-resort-2026-11-21.json"));
        Assert.True(Exists("data/settings.json"));
    }

    [Fact]
    public void Both_names_there_and_neither_readable_leaves_both_alone()
    {
        Write("data/mod_lists.json", "old");
        Write("data/modLists.json", "new");

        DataFolderMigration.Run(_root, Path.Combine(_root, "data"));

        Assert.Equal("old", File.ReadAllText(Path.Combine(_root, "data", "mod_lists.json")));
        Assert.Equal("new", File.ReadAllText(Path.Combine(_root, "data", "modLists.json")));
        Assert.Equal(DataFolderMigration.Outcome.BothKept, DataFolderMigration.Rename(Path.Combine(_root, "data"), "mod_lists.json", "modLists.json"));
    }

    [Fact]
    public void A_second_run_and_a_fresh_folder_do_nothing()
    {
        Write("data/mod_notes.json");
        DataFolderMigration.Run(_root, Path.Combine(_root, "data"));

        Assert.Equal(DataFolderMigration.Outcome.Nothing, DataFolderMigration.Rename(Path.Combine(_root, "data"), "mod_notes.json", "modNotes.json"));
        Assert.Equal(DataFolderMigration.Outcome.Nothing, DataFolderMigration.Rename(Path.Combine(_root, "nowhere"), "Data", "data"));
        Assert.True(Exists("data/modNotes.json"));
    }

    private string Data => Path.Combine(_root, "data");

    private void Run() => DataFolderMigration.Run(_root, Data);

    private string SptFile(string relative)
    {
        Write("spt/" + relative);
        return relative;
    }

    private string Record(int modId, string version, string file, bool isAddon = false) => $$"""
        { "ModId": {{modId}}, "IsAddon": {{(isAddon ? "true" : "false")}}, "Name": "mod {{modId}}", "VersionId": 1, "Version": "{{version}}", "InstalledAt": "2026-10-12T14:37:33+00:00", "Files": ["{{file}}"], "Folders": [], "InstallPath": {{System.Text.Json.JsonSerializer.Serialize(Path.Combine(_root, "spt"))}} }
        """;

    [Fact]
    public void Records_written_by_v1_31_1_and_older_are_still_found()
    {
        Write("data/installed-mods.json", $$"""{ "Mods": [ {{Record(1, "1.0.0", "BepInEx/plugins/a.dll")}} ] }""");

        Run();

        Assert.Equal("1.0.0", Assert.Single(new ModInstallManifestService(Path.Combine(Data, "installedMods.json")).Load().Mods).Version);
    }

    [Fact]
    public void Old_records_join_the_new_ones_and_the_new_one_wins()
    {
        SptFile("BepInEx/plugins/a.dll");
        SptFile("BepInEx/plugins.disabled/b.dll");
        SptFile("BepInEx/plugins/addon.dll");
        Write("data/installed-mods.json",
            $$"""{ "Mods": [ {{Record(1, "1.0.0", "BepInEx/plugins/a.dll")}}, {{Record(2, "3.0.0", "BepInEx/plugins/b.dll")}}, {{Record(1, "5.0.0", "BepInEx/plugins/addon.dll", isAddon: true)}} ] }""");
        Write("data/installedMods.json", $$"""{ "Mods": [ {{Record(1, "2.0.0", "BepInEx/plugins/a.dll")}} ] }""");

        Run();

        var mods = new ModInstallManifestService(Path.Combine(Data, "installedMods.json")).Load().Mods;
        Assert.Equal(["1:False:2.0.0", "2:False:3.0.0", "1:True:5.0.0"], mods.Select(m => $"{m.ModId}:{m.IsAddon}:{m.Version}"));
        Assert.False(Exists("data/installed-mods.json"));
        Assert.True(Exists("data/backups/oldNames/installed-mods.json"));
        Assert.Single(Directory.GetFiles(Path.Combine(Data, "backups", "installedMods.json")));
    }

    [Fact]
    public void An_old_record_whose_files_are_gone_is_left_out()
    {
        SptFile("BepInEx/plugins/a.dll");
        Write("data/installed-mods.json",
            $$"""{ "Mods": [ {{Record(1, "1.0.0", "BepInEx/plugins/a.dll")}}, {{Record(2, "1.0.0", "BepInEx/plugins/gone.dll")}} ] }""");
        Write("data/installedMods.json", """{ "Mods": [] }""");

        Run();

        Assert.Equal(1, Assert.Single(new ModInstallManifestService(Path.Combine(Data, "installedMods.json")).Load().Mods).ModId);
    }

    [Fact]
    public void Old_records_are_kept_when_the_install_cannot_be_reached()
    {
        Write("data/installed-mods.json", $$"""{ "Mods": [ {{Record(1, "1.0.0", "BepInEx/plugins/a.dll")}} ] }""");
        Write("data/installedMods.json", """{ "Mods": [] }""");

        Run();

        Assert.Single(new ModInstallManifestService(Path.Combine(Data, "installedMods.json")).Load().Mods);
    }

    [Fact]
    public void Old_lists_join_the_new_ones()
    {
        var oldList = new ModList { Id = Guid.NewGuid(), Name = "old", CreatedAt = DateTimeOffset.UnixEpoch };
        var newList = new ModList { Id = Guid.NewGuid(), Name = "new", CreatedAt = DateTimeOffset.UnixEpoch };
        new ModListStore(Path.Combine(Data, "mod_lists.json")).Save(new ModListData { SchemaVersion = 1, Lists = { oldList }, ActiveListId = oldList.Id });
        new ModListStore(Path.Combine(Data, "modLists.json")).Save(new ModListData { SchemaVersion = 1, Lists = { newList } });

        Run();

        var merged = new ModListStore(Path.Combine(Data, "modLists.json")).Load();
        Assert.Equal(["new", "old"], merged.Lists.Select(l => l.Name));
        Assert.Equal(oldList.Id, merged.ActiveListId);
    }

    [Fact]
    public void Old_groups_go_after_the_new_ones_and_a_newer_assignment_stays()
    {
        const string a = "aaaaaaaa-0000-0000-0000-000000000000", b = "bbbbbbbb-0000-0000-0000-000000000000", c = "cccccccc-0000-0000-0000-000000000000";
        Write("data/mod_groups.json", $$"""{ "Groups": [ { "Id": "{{b}}", "Name": "b", "SortOrder": 1 }, { "Id": "{{a}}", "Name": "a", "SortOrder": 0 } ], "Assignments": { "x": "{{a}}", "y": "{{b}}" }, "SeededAddons": ["one"] }""");
        Write("data/modGroups.json", $$"""{ "Groups": [ { "Id": "{{c}}", "Name": "c", "SortOrder": 0 } ], "Assignments": { "x": "{{c}}" }, "SeededAddons": ["one", "two"] }""");

        Run();

        var merged = JsonNode.Parse(File.ReadAllText(Path.Combine(Data, "modGroups.json")))!;
        Assert.Equal(["c0", "a1", "b2"], merged["Groups"]!.AsArray().Select(g => $"{g!["Name"]}{g["SortOrder"]}"));
        Assert.Equal(c, (string?)merged["Assignments"]!["x"]);
        Assert.Equal(b, (string?)merged["Assignments"]!["y"]);
        Assert.Equal(2, merged["SeededAddons"]!.AsArray().Count);
    }

    [Fact]
    public void Old_notes_and_links_join_the_new_ones()
    {
        Write("data/mod_notes.json", """{ "a": "old a", "b": "old b" }""");
        Write("data/modNotes.json", """{ "a": "new a" }""");
        Write("data/mod-links.json", """{ "folders": { "Foo": { "modId": 1, "isAddon": false } }, "addonFiles": [ { "addonId": 7, "files": ["x"] } ] }""");
        Write("data/modLinks.json", """{ "folders": { "foo": { "modId": 2, "isAddon": false }, "Bar": { "modId": 3, "isAddon": false } }, "addonFiles": [] }""");

        Run();

        var notes = new ModNoteStore(Path.Combine(Data, "modNotes.json"));
        Assert.Equal("new a", notes.For("a"));
        Assert.Equal("old b", notes.For("b"));
        var links = new ModLinkStore(Path.Combine(Data, "modLinks.json")).Load();
        Assert.Equal(["foo:2", "Bar:3"], links.Folders.Select(f => $"{f.Key}:{f.Value.ModId}"));
        Assert.Equal(7, Assert.Single(links.AddonFiles).AddonId);
    }

    [Fact]
    public void An_old_cache_is_set_aside_and_two_folders_become_one()
    {
        Write("data/mod_cache.json", "old");
        Write("data/modCache.json", "new");
        Write("data/config-backups/one/a.cfg");
        Write("data/configBackups/two/b.cfg");

        Run();

        Assert.Equal("new", File.ReadAllText(Path.Combine(Data, "modCache.json")));
        Assert.True(Exists("data/backups/oldNames/mod_cache.json"));
        Assert.True(Exists("data/configBackups/one/a.cfg"));
        Assert.True(Exists("data/configBackups/two/b.cfg"));
        Assert.False(Exists("data/config-backups"));
    }

    [Fact]
    public void A_file_both_folders_hold_is_never_overwritten()
    {
        Write("data/config-backups/one/a.cfg", "old");
        Write("data/configBackups/one/a.cfg", "new");

        Run();

        Assert.Equal("old", File.ReadAllText(Path.Combine(Data, "config-backups", "one", "a.cfg")));
        Assert.Equal("new", File.ReadAllText(Path.Combine(Data, "configBackups", "one", "a.cfg")));
    }

    [Fact]
    public void Something_deleted_after_the_merge_does_not_come_back()
    {
        Write("data/mod_notes.json", """{ "a": "old a" }""");
        Write("data/modNotes.json", """{ }""");
        Run();
        new ModNoteStore(Path.Combine(Data, "modNotes.json")).Set("a", null);

        Run();

        Assert.Null(new ModNoteStore(Path.Combine(Data, "modNotes.json")).For("a"));
    }

    [Theory]
    [InlineData("{ broken", """{ "Mods": [] }""")]
    [InlineData("""{ "Mods": [] }""", "{ broken")]
    public void A_damaged_file_on_either_side_leaves_both_alone(string old, string current)
    {
        Write("data/installed-mods.json", old);
        Write("data/installedMods.json", current);

        Run();

        Assert.Equal(old, File.ReadAllText(Path.Combine(Data, "installed-mods.json")));
        Assert.Equal(current, File.ReadAllText(Path.Combine(Data, "installedMods.json")));
    }
}
