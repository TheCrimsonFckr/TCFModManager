using System.Globalization;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

//
// OPEN-103 S6 (R2): a data file that can't be read is replaced by its newest good backup.
//
public class DamagedDataFileTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "tcfmm-damaged-" + Guid.NewGuid().ToString("N"));

    public DamagedDataFileTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private string P(string name) => Path.Combine(_root, name);

    private string[] Copies(string name) => Directory.GetFiles(_root, name + ".damaged-*");

    private List<DamagedFile> Mine() => [.. DamagedFiles.Take().Where(d => d.Path.StartsWith(_root, StringComparison.Ordinal))];

    private static InstalledModRecord Record(int id) =>
        new() { ModId = id, Name = $"Mod {id}", Version = "1.0.0", InstalledAt = DateTimeOffset.UtcNow };

    private void Backup(string file, DateTime taken, string text)
    {
        var folder = SafeFile.BackupFolderFor(P(file));
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, taken.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + Path.GetExtension(file)), text);
    }

    private static string Manifest(params int[] ids) =>
        System.Text.Json.JsonSerializer.Serialize(new ModInstallManifest { Mods = [.. ids.Select(Record)] });

    [Theory]
    [InlineData("")]
    [InlineData("\0\0\0\0\0\0\0\0")]
    [InlineData("{ \"Mods\": [ { \"ModId\": 1, \"Name\": \"cut off")]
    [InlineData("{ \"Mods\": 5 }")]
    public void TheNewestBackupIsLoaded_AndPutBack(string damaged)
    {
        Backup("installedMods.json", DateTime.Now.AddDays(-2), Manifest(1));
        var newest = Manifest(1, 2);
        Backup("installedMods.json", DateTime.Now.AddDays(-1), newest);
        File.WriteAllText(P("installedMods.json"), damaged);
        var service = new ModInstallManifestService(P("installedMods.json"));

        Assert.Equal([1, 2], service.Load().Mods.Select(m => m.ModId));
        Assert.Equal(newest, File.ReadAllText(P("installedMods.json")));
        Assert.Equal(damaged, File.ReadAllText(Assert.Single(Copies("installedMods.json"))));
    }

    [Fact]
    public void TheNextInstallKeepsTheOlderRecords()
    {
        var service = new ModInstallManifestService(P("installedMods.json"));
        service.Change(m => m.Mods.Add(Record(1)));
        service.Change(m => m.Mods.Add(Record(2)));
        File.WriteAllBytes(P("installedMods.json"), new byte[200]);

        service.Change(m => m.Mods.Add(Record(3)));

        Assert.Equal([1, 3], service.Load().Mods.Select(m => m.ModId));
    }

    [Fact]
    public void ABackupThatIsDamagedTooIsSkipped()
    {
        Backup("installedMods.json", DateTime.Now.AddDays(-3), Manifest(1));
        Backup("installedMods.json", DateTime.Now.AddDays(-2), "{ \"Mods\": 5 }");
        Backup("installedMods.json", DateTime.Now.AddDays(-1), "null");
        File.WriteAllText(SafeFile.BackupFolderFor(P("installedMods.json")) + "/zz-not-a-backup.json", Manifest(9));
        File.WriteAllText(P("installedMods.json"), "{ cut");

        Assert.Equal([1], new ModInstallManifestService(P("installedMods.json")).Load().Mods.Select(m => m.ModId));
    }

    [Fact]
    public void ModListsAndGroupsComeBackToo()
    {
        var lists = new ModListStore(P("modLists.json"));
        lists.Add(new ModList { Id = Guid.NewGuid(), Name = "Mine", CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow });
        lists.SetPinned(["a"], true);
        File.WriteAllText(P("modLists.json"), "{ \"Lists\": [ oops");

        Assert.Equal("Mine", Assert.Single(new ModListStore(P("modLists.json")).Load().Lists).Name);
    }

    [Fact]
    public void AThemeComesBack_WhicheverWayItIsRead()
    {
        var store = new ThemeStore(P("themes"));
        var id = store.Save(new ThemeDefinition { Name = "First" }).Id;
        store.Save(new ThemeDefinition { Id = id, Name = "Second" });
        var path = Path.Combine(P("themes"), id + ".json");

        File.WriteAllText(path, "{ cut");
        Assert.Equal("First", store.Find(id)?.Name);

        File.WriteAllText(path, "{ cut again");
        Assert.Equal("First", Assert.Single(store.LoadAll()).Name);
    }

    [Fact]
    public void AFileInUseIsNotReplacedByItsBackup()
    {
        Backup("installedMods.json", DateTime.Now.AddDays(-1), Manifest(1));
        File.WriteAllText(P("installedMods.json"), Manifest(1, 2));

        using (new FileStream(P("installedMods.json"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.ThrowsAny<IOException>(() => new ModInstallManifestService(P("installedMods.json")).Load());

        Assert.Equal(2, new ModInstallManifestService(P("installedMods.json")).Load().Mods.Count);
        Assert.Empty(Copies("installedMods.json"));
    }

    [Fact]
    public void WhatHappenedIsTold_OnceForEachTime()
    {
        var file = P("modNotes.json");
        var taken = new DateTime(2026, 12, 20, 9, 30, 15, 250);
        Backup("modNotes.json", taken, "{ \"a\": \"note\" }");
        File.WriteAllText(file, "{ cut");
        var raised = 0;
        void Count() => raised++;

        DamagedFiles.Found += Count;
        try
        {
            new JsonFile<Dictionary<string, string>>(file, keepBackups: true).Read();
            new JsonFile<Dictionary<string, string>>(file, keepBackups: true).Read();
        }
        finally { DamagedFiles.Found -= Count; }

        var told = Assert.Single(Mine());
        Assert.True(raised >= 1);
        Assert.True(told.Restored);
        Assert.Equal(taken, told.BackupFrom);
        Assert.Equal(Assert.Single(Copies("modNotes.json")), told.Copy);
        Assert.Empty(Mine());

        File.WriteAllText(file, "{ cut");
        new JsonFile<Dictionary<string, string>>(file, keepBackups: true).Read();
        Assert.Single(Mine());
    }

    [Fact]
    public void WithNoGoodBackup_ItStartsEmpty_AndSaysSoOnce()
    {
        File.WriteAllText(P("modNotes.json"), "{ cut");
        var file = new JsonFile<Dictionary<string, string>>(P("modNotes.json"), keepBackups: true);

        Assert.Null(file.Read());
        Assert.Null(file.Read());

        var told = Assert.Single(Mine());
        Assert.False(told.Restored);
        Assert.Equal(Assert.Single(Copies("modNotes.json")), told.Copy);
        Assert.Equal("{ cut", File.ReadAllText(P("modNotes.json")));
    }

    [Fact]
    public void ACacheWithNoBackupsSaysNothing()
    {
        File.WriteAllText(P("cache.json"), "{ cut");

        Assert.Null(new JsonFile<Dictionary<string, string>>(P("cache.json")).Read());
        Assert.Empty(Mine());
    }

    [Fact]
    public void AThemeFromANewerVersionIsLeftAlone()
    {
        var store = new ThemeStore(P("themes"));
        var id = store.Save(new ThemeDefinition { Name = "First" }).Id;
        store.Save(new ThemeDefinition { Id = id, Name = "Second" });
        var path = Path.Combine(P("themes"), id + ".json");
        const string newer = "{ \"SchemaVersion\": 99, \"Theme\": { \"Name\": \"Later\" } }";
        File.WriteAllText(path, newer);

        Assert.Empty(store.LoadAll());
        Assert.Null(store.Find(id));
        Assert.Equal(newer, File.ReadAllText(path));
        Assert.Empty(Mine());
    }

    [Fact]
    public async Task ManyReadersAtOnceGetTheBackup_AndLoseNoChange()
    {
        Backup("installedMods.json", DateTime.Now.AddDays(-1), Manifest(1));
        File.WriteAllText(P("installedMods.json"), "{ cut");
        var service = new ModInstallManifestService(P("installedMods.json"));

        await Task.WhenAll(Enumerable.Range(2, 8).Select(id => Task.Run(() => service.Change(m => m.Mods.Add(Record(id))))));

        Assert.Equal(Enumerable.Range(1, 9), service.Load().Mods.Select(m => m.ModId).Order());
        Assert.Single(Mine());
    }

    private sealed class CannotBeReplaced : IDisposable
    {
        private readonly FileStream? _open;
        private readonly string _folder;

        public CannotBeReplaced(string file)
        {
            _folder = Path.GetDirectoryName(file)!;
            if (OperatingSystem.IsWindows()) _open = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            else File.SetUnixFileMode(_folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        public void Dispose()
        {
            _open?.Dispose();
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(_folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFilePutBackAtTheSecondTryIsToldOnce(bool takenInBetween)
    {
        var file = P("modNotes.json");
        Backup("modNotes.json", DateTime.Now.AddDays(-1), "{ \"a\": \"note\" }");
        File.WriteAllText(file, "{ cut");
        SafeFile.PreserveDamaged(file);
        string Read() => new JsonFile<Dictionary<string, string>>(file, keepBackups: true).Read()!["a"];

        using (new CannotBeReplaced(file))
        {
            Assert.Equal("note", Read());
            Assert.Equal("note", Read());
        }

        Assert.Equal("{ cut", File.ReadAllText(file));
        if (takenInBetween) Assert.Single(Mine());

        Assert.Equal("note", Read());
        Assert.Equal("{ \"a\": \"note\" }", File.ReadAllText(file));
        Assert.Equal(takenInBetween ? 0 : 1, Mine().Count);

        File.WriteAllText(file, "{ cut");
        Assert.Equal("note", Read());
        Assert.Single(Mine());
    }

    [Fact]
    public void ReadersAtTheSameMomentPutItBackOnce()
    {
        for (var round = 0; round < 20; round++)
        {
            var name = $"notes{round}.json";
            Backup(name, DateTime.Now.AddDays(-1), "{ \"a\": \"note\" }");
            File.WriteAllText(P(name), "{ cut");
            using var together = new Barrier(4);

            Parallel.For(0, 4, new ParallelOptions { MaxDegreeOfParallelism = 4 }, _ =>
            {
                together.SignalAndWait(TimeSpan.FromSeconds(5));
                Assert.Equal("note", new JsonFile<Dictionary<string, string>>(P(name), keepBackups: true).Read()!["a"]);
            });

            Assert.Equal("{ cut", File.ReadAllText(Assert.Single(Copies(name))));
            Assert.Single(Mine());
        }
    }

    [Fact]
    public void AMissingFileIsNotBroughtBack()
    {
        Backup("installedMods.json", DateTime.Now.AddDays(-1), Manifest(1));

        Assert.Empty(new ModInstallManifestService(P("installedMods.json")).Load().Mods);
        Assert.False(File.Exists(P("installedMods.json")));
    }
}
