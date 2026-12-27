using System.Globalization;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

//
// OPEN-103 S7: a value settings.json holds that this version doesn't know costs that setting only.
//
public class UnknownSettingTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "tcfmm-settings-" + Guid.NewGuid().ToString("N"));

    public UnknownSettingTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private string File_ => Path.Combine(_root, "settings.json");

    private AppSettings Load(string json)
    {
        File.WriteAllText(File_, json);
        return new SettingsService(File_).Load();
    }

    private List<DamagedFile> Told() => [.. DamagedFiles.Take().Where(d => d.Path.StartsWith(_root, StringComparison.Ordinal))];

    [Theory]
    [InlineData("\"RemovedModsRetention\": \"SixtyDays\"")]
    [InlineData("\"Theme\": \"Sepia\"")]
    [InlineData("\"UiScale\": \"big\"")]
    [InlineData("\"UiScale\": null")]
    [InlineData("\"UiScale\": 1e40")]
    [InlineData("\"ServerMap\": 5")]
    [InlineData("\"HiddenModTools\": { \"a\": 1 }")]
    public void OnlyThatSettingIsLost(string bad)
    {
        var read = Load("{ \"SptInstallPath\": \"G:\\\\SPT\", " + bad + ", \"FollowedAuthors\": [ { \"Id\": 7, \"Name\": \"Someone\" } ] }");

        Assert.Equal(@"G:\SPT", read.SptInstallPath);
        Assert.Equal("Someone", Assert.Single(read.FollowedAuthors).Name);
        Assert.Equal(RemovedModsRetention.FourteenDays, read.RemovedModsRetention);
        Assert.Equal(ThemePreference.FollowSystem, read.Theme);
        Assert.Equal(100, read.UiScale);
        Assert.Empty(read.HiddenModTools);
        Assert.Empty(Told());
    }

    [Fact]
    public void SeveralAtOnce_AndInsideOtherSettings()
    {
        var read = Load("""
            {
              "Theme": "Sepia",
              "ServerMap": { "Host": "10.0.0.5", "Port": "abc", "SharedKey": "key" },
              "UpdateNotifications": { "Enabled": true, "Interval": "EveryFullMoon" },
              "CardLayouts": [ { "Name": "Mine", "Size": "Gigantic" }, { "Name": "Second" } ],
              "SkippedUpdates": { "mod:12": 5, "it's.odd": {}, "addon:3": "1.2.0" },
              "FollowedMods": [ 5, { "Name": "Kept" } ],
              "Animations": "Sideways"
            }
            """);

        Assert.Equal("10.0.0.5", read.ServerMap.Host);
        Assert.Equal("key", read.ServerMap.SharedKey);
        Assert.Equal(new ServerMapSettings().Port, read.ServerMap.Port);
        Assert.True(read.UpdateNotifications.Enabled);
        Assert.Equal(["Mine", "Second"], read.CardLayouts.Select(l => l.Name));
        Assert.Equal("1.2.0", Assert.Single(read.SkippedUpdates).Value);
        Assert.Equal("Kept", Assert.Single(read.FollowedMods).Name);
    }

    [Fact]
    public void TheFileIsNewerThanItsBackup_SoTheBackupIsNotUsed()
    {
        var folder = SafeFile.BackupFolderFor(File_);
        Directory.CreateDirectory(folder);
        File.WriteAllText(
            Path.Combine(folder, DateTime.Now.AddDays(-1).ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + ".json"),
            """{ "SptInstallPath": "D:\\Old" }""");
        const string json = """{ "SptInstallPath": "G:\\SPT", "Theme": "Sepia" }""";

        Assert.Equal(@"G:\SPT", Load(json).SptInstallPath);
        Assert.Equal(json, File.ReadAllText(File_));
        Assert.Empty(Directory.GetFiles(_root, "settings.json.damaged-*"));
        Assert.Empty(Told());
    }

    [Theory]
    [InlineData("{ \"SptInstallPath\": \"G:")]
    [InlineData("[ 1, 2 ]")]
    [InlineData("{ \"Theme\": \"Sepia\", \"UiScale\": 1, \"UiScale\": 2 ")]
    public void AFileThatIsBrokenAltogetherStillCountsAsDamaged(string json)
    {
        Assert.Null(Load(json).SptInstallPath);
        Assert.False(Assert.Single(Told()).Restored);
    }

    [Fact]
    public void OtherFilesDontSkipValues()
    {
        File.WriteAllText(Path.Combine(_root, "installedMods.json"), """{ "Mods": [ { "ModId": "x" } ] }""");

        Assert.Empty(new ModInstallManifestService(Path.Combine(_root, "installedMods.json")).Load().Mods);
        Assert.Single(Told());
    }
}
