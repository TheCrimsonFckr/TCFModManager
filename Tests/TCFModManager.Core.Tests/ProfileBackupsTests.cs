using System.IO.Compression;
using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

// OPEN-12 F4 / OPEN-99: copies of the SPT profiles, one per profile, grouped by the act that took them.
public class ProfileBackupsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "TCFModManagerProfileTests_" + Guid.NewGuid());
    private readonly string _install;
    private readonly string _profiles;
    private readonly ProfileBackups _backups;

    public ProfileBackupsTests()
    {
        _install = Path.Combine(_root, "SPT install");
        Directory.CreateDirectory(Path.Combine(_install, "SPT"));
        File.WriteAllText(Path.Combine(_install, "SPT", "SPT.Server.exe"), "");
        _profiles = Path.Combine(_install, "SPT", "user", "profiles");
        Directory.CreateDirectory(_profiles);
        _backups = new ProfileBackups(Path.Combine(_root, "backups"), keep: 3);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        GC.SuppressFinalize(this);
    }

    private void Profile(string id, string text) => File.WriteAllText(Path.Combine(_profiles, id + ".json"), text);

    private string ProfileText(string id) => File.ReadAllText(Path.Combine(_profiles, id + ".json"));

    private static string Named(string name, string marker) => $$"""{"info":{"username":"{{name}}"},"m":"{{marker}}"}""";

    [Fact]
    public void TheProfilesFolder_IsUnderTheServersOwnFolder()
    {
        Assert.Equal(_profiles, ProfileBackups.ProfilesFolder(_install));
    }

    [Fact]
    public void AnAct_CopiesEachProfile_OnItsOwn()
    {
        Profile("a", Named("Trapp", "1"));
        Profile("b", Named("Skip", "1"));

        var act = _backups.BackupIfChanged(_install, ProfileBackups.BeforeInstall, "Definitive Weapon Variants");

        Assert.NotNull(act);
        Assert.Equal(2, act.Files);
        Assert.Equal(ProfileBackups.BeforeInstall, act.Reason);
        Assert.Equal("Definitive Weapon Variants", act.Detail);
        Assert.Equal(["a", "b"], act.Copies.Select(c => c.ProfileId).Order());
        Assert.Equal(["Skip", "Trapp"], act.Copies.Select(c => c.ProfileName).Order());

        var copy = Assert.Single(_backups.CopiesOf(_install, "a"));
        Assert.Equal("Trapp", copy.ProfileName);
        Assert.Equal("Definitive Weapon Variants", copy.Detail);
        Assert.False(copy.InWholeFolder);
    }

    [Fact]
    public void ACopyIsNamedAsThePlayCardNamesIt_TheNicknameOnceThereIsOne()
    {
        Profile("a", """{"info":{"username":"login"},"characters":{"pmc":{"Info":{"Nickname":"Trapp"}}}}""");
        Profile("b", """{"info":{"username":"fresh"},"characters":{"pmc":{"Info":{"Nickname":""}}}}""");
        Profile("c", "not json");

        _backups.BackupIfChanged(_install, ProfileBackups.BeforeInstall);

        Assert.Equal("Trapp", Assert.Single(_backups.CopiesOf(_install, "a")).ProfileName);
        Assert.Equal("fresh", Assert.Single(_backups.CopiesOf(_install, "b")).ProfileName);
        Assert.Null(Assert.Single(_backups.CopiesOf(_install, "c")).ProfileName);
    }

    [Fact]
    public void WhatTheActWasAbout_IsKeptWithEveryCopy_AndTheAct()
    {
        Profile("a", "1");
        _backups.BackupIfChanged(_install, ProfileBackups.BeforeList, "Hardcore list");

        Assert.Equal("Hardcore list", Assert.Single(_backups.List(_install)).Detail);
        Assert.Equal("Hardcore list", Assert.Single(_backups.CopiesOf(_install, "a")).Detail);
    }

    [Fact]
    public void OnlyProfilesThatChanged_AreCopied()
    {
        Profile("a", "1");
        Profile("b", "1");
        Assert.NotNull(_backups.BackupIfChanged(_install, ProfileBackups.BeforeInstall));
        Assert.Null(_backups.BackupIfChanged(_install, ProfileBackups.BeforeRemove));

        Profile("a", "2");
        var act = _backups.BackupIfChanged(_install, ProfileBackups.BeforeRemove);

        Assert.Equal("a", Assert.Single(act!.Copies).ProfileId);
        Assert.Equal(2, _backups.List(_install).Count);
        Assert.Single(_backups.CopiesOf(_install, "b"));
    }

    [Fact]
    public void NoCopy_WhenThereAreNoProfiles()
    {
        Assert.Null(_backups.BackupIfChanged(_install, ProfileBackups.BeforeInstall));
        Assert.Empty(_backups.List(_install));
    }

    [Fact]
    public void TheNewestFew_AreKeptPerProfile()
    {
        Profile("b", "kept");
        for (var i = 0; i < 5; i++)
        {
            Profile("a", i.ToString());
            Assert.NotNull(_backups.BackupIfChanged(_install, ProfileBackups.BeforeInstall));
        }

        var kept = _backups.CopiesOf(_install, "a");
        Assert.Equal(3, kept.Count);
        Assert.Equal("4", ReadCopy(kept[0]));

        // A busy profile never pushes out another's copy.
        Assert.Single(_backups.CopiesOf(_install, "b"));
    }

    [Fact]
    public void PuttingAnActBack_RestoresItsProfiles_CopiesWhatWasThere_AndLeavesNewerProfiles()
    {
        Profile("a", "old");
        var act = _backups.BackupIfChanged(_install, ProfileBackups.BeforeRemove)!;

        Profile("a", "broken");
        Profile("new", "made later");

        var before = _backups.Restore(act, _install);

        Assert.Equal("old", ProfileText("a"));
        Assert.Equal("made later", ProfileText("new"));

        // What was there is itself a copy, so the restore can be undone.
        Assert.NotNull(before);
        Assert.Equal(ProfileBackups.BeforeRestore, before.Reason);
        _backups.Restore(before, _install);
        Assert.Equal("broken", ProfileText("a"));
    }

    [Fact]
    public void PuttingOneProfileBack_LeavesTheOthersAsTheyAre()
    {
        Profile("a", "a old");
        Profile("b", "b old");
        _backups.BackupIfChanged(_install, ProfileBackups.BeforeDisable);

        Profile("a", "a now");
        Profile("b", "b now");

        var before = _backups.RestoreProfile(_backups.CopiesOf(_install, "a").Last(), _install);

        Assert.Equal("a old", ProfileText("a"));
        Assert.Equal("b now", ProfileText("b"));
        Assert.Equal("a", Assert.Single(before!.Copies).ProfileId);
    }

    [Fact]
    public void EachInstallKeepsItsOwnCopies()
    {
        Profile("a", "1");
        _backups.BackupIfChanged(_install, ProfileBackups.BeforeInstall);

        var other = Path.Combine(_root, "Other install");
        Directory.CreateDirectory(Path.Combine(other, "SPT", "user", "profiles"));
        File.WriteAllText(Path.Combine(other, "SPT", "SPT.Server.exe"), "");

        Assert.Single(_backups.List(_install));
        Assert.Empty(_backups.List(other));
        Assert.NotEqual(_backups.FolderFor(_install), _backups.FolderFor(other));
    }

    [Fact]
    public void BackUpNow_CopiesEvenWhenNothingChanged_EveryProfileOrTheOneNamed()
    {
        Profile("a", "1");
        Profile("b", "1");
        _backups.BackupIfChanged(_install, ProfileBackups.BeforeInstall);

        var all = _backups.BackupNow(_install);
        Assert.Equal(ProfileBackups.ByHand, all!.Reason);
        Assert.Equal(2, all.Files);

        var one = _backups.BackupNow(_install, "b");
        Assert.Equal("b", Assert.Single(one!.Copies).ProfileId);
        Assert.Equal(3, _backups.CopiesOf(_install, "b").Count);
    }

    [Fact]
    public void ASnapshot_HoldsEveryProfile_SoPuttingItBackUndoesEverything()
    {
        Profile("a", "1");
        Profile("b", "1");
        _backups.BackupIfChanged(_install, ProfileBackups.BeforeInstall);

        Assert.True(_backups.TrySnapshot(_install, ProfileBackups.BeforeSearch, out var snapshot));
        Assert.Equal(2, snapshot!.Files);

        Profile("a", "2");
        Profile("b", "2");
        _backups.Restore(snapshot, _install);

        Assert.Equal("1", ProfileText("a"));
        Assert.Equal("1", ProfileText("b"));
    }

    [Fact]
    public void PuttingBackTheOldestCopy_WhenAllAreKept_StillWorks_AndKeepsIt()
    {
        for (var i = 0; i < 3; i++)
        {
            Profile("a", "v" + i);
            _backups.BackupIfChanged(_install, ProfileBackups.BeforeInstall);
        }

        Profile("a", "now");
        var oldest = _backups.CopiesOf(_install, "a").Last();

        _backups.RestoreProfile(oldest, _install);

        Assert.Equal("v0", ProfileText("a"));
        Assert.Contains(_backups.CopiesOf(_install, "a"), c => c.Path == oldest.Path);
    }

    // ---- SPT's own backups (user/profiles/backups, one per server start) ----

    private void SptBackup(string stamp, string text)
    {
        var folder = Path.Combine(_profiles, "backups", stamp);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "a.json"), text);
    }

    [Fact]
    public void SptsOwnBackups_AreLeftOut_AndANewOneIsNotAChange()
    {
        Profile("a", "1");
        SptBackup("2026-09-25_23-23-04", "0");

        var act = _backups.BackupIfChanged(_install, ProfileBackups.BeforeInstall);
        Assert.Equal("a", Assert.Single(act!.Copies).ProfileId);

        SptBackup("2026-09-26_16-33-36", "1");
        Assert.Null(_backups.BackupIfChanged(_install, ProfileBackups.BeforeRemove));
    }

    [Fact]
    public void WhereSptKeepsItsBackups_IsReadFromItsConfig()
    {
        var configs = Path.Combine(_install, "SPT", "SPT_Data", "configs");
        Directory.CreateDirectory(configs);

        File.WriteAllText(Path.Combine(configs, "backup.json"), """{ "enabled": true, "directory": "./user/profiles/old copies", }""");
        Assert.Equal("old copies", ProfileBackups.SptOwnBackupFolder(_install));

        File.WriteAllText(Path.Combine(configs, "backup.json"), """{ "directory": "./user/profile-backups" }""");
        Assert.Null(ProfileBackups.SptOwnBackupFolder(_install));

        File.Delete(Path.Combine(configs, "backup.json"));
        var spt3 = Path.Combine(_install, "SPT", "SPT_Data", "Server", "configs");
        Directory.CreateDirectory(spt3);
        File.WriteAllText(Path.Combine(spt3, "backup.json"), """{ "directory": "./user/profiles/spt3-backups" }""");
        Assert.Equal("spt3-backups", ProfileBackups.SptOwnBackupFolder(_install));
        File.Delete(Path.Combine(spt3, "backup.json"));

        File.WriteAllText(Path.Combine(configs, "backup.json"), "{ not json");
        Assert.Equal("backups", ProfileBackups.SptOwnBackupFolder(_install));
    }

    // ---- Copies made before OPEN-99: a zip of the whole folder ----

    private string OldCopy(string stamp, params (string Name, string Text)[] entries)
    {
        var folder = _backups.FolderFor(_install);
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"{stamp}_install_abcdef123456.zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, text) in entries)
        {
            using var w = new StreamWriter(zip.CreateEntry(name).Open());
            w.Write(text);
        }

        return path;
    }

    [Fact]
    public void AnOldWholeFolderCopy_IsListed_AndPutsBackWithoutSptsOwnBackups()
    {
        OldCopy("20260101-000000-000", ("a.json", "old"), ("backups/2025-01-01_00-00-00/a.json", "ancient"));

        Profile("a", "new");
        var listed = Assert.Single(_backups.List(_install));
        Assert.True(listed.IsWholeFolder);
        Assert.Equal(1, listed.Files);

        _backups.Restore(listed, _install);

        Assert.Equal("old", ProfileText("a"));
        Assert.False(Directory.Exists(Path.Combine(_profiles, "backups")));
    }

    [Fact]
    public void OneProfile_PutsBackOutOfAnOldWholeFolderCopy()
    {
        OldCopy("20260101-000000-000", ("a.json", "a old"), ("b.json", "b old"));
        Profile("a", "a now");
        Profile("b", "b now");

        var copy = Assert.Single(_backups.CopiesOf(_install, "a"));
        Assert.True(copy.InWholeFolder);

        _backups.RestoreProfile(copy, _install);

        Assert.Equal("a old", ProfileText("a"));
        Assert.Equal("b now", ProfileText("b"));
    }

    [Fact]
    public void AnOldWholeFolderCopy_Goes_OnceEveryProfileInItHasEnoughNewerCopies()
    {
        var old = OldCopy("20260101-000000-000", ("a.json", "old"));

        for (var i = 0; i < 2; i++)
        {
            Profile("a", "v" + i);
            _backups.BackupIfChanged(_install, ProfileBackups.BeforeInstall);
        }

        Assert.True(File.Exists(old));

        Profile("a", "v2");
        _backups.BackupIfChanged(_install, ProfileBackups.BeforeInstall);

        Assert.False(File.Exists(old));
    }

    private static string ReadCopy(ProfileCopy copy)
    {
        using var file = File.OpenRead(copy.Path);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip);
        return reader.ReadToEnd();
    }
}
