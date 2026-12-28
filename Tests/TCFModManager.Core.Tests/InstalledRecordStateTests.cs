using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

// OPEN-103 S19 part 7: what a record's files on disk say about the mod.
public sealed class InstalledRecordStateTests : IDisposable
{
    private readonly string _install = Path.Combine(Path.GetTempPath(), "tcfmm-record-state-" + Guid.NewGuid().ToString("N"));

    public InstalledRecordStateTests() => Directory.CreateDirectory(_install);

    public void Dispose() => Directory.Delete(_install, recursive: true);

    private void Place(string relative)
    {
        var full = Path.Combine(_install, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, "x");
    }

    private static InstalledModRecord Record(string[] files, params string[] folders) => new()
    {
        ModId = 1,
        Name = "Test",
        Version = "1.0.0",
        InstalledAt = DateTimeOffset.UnixEpoch,
        Files = [.. files],
        Folders = [.. folders],
        IsAppManaged = files.Length > 0,
    };

    private RecordState StateOf(InstalledModRecord record) => InstalledRecordState.Of(_install, record);

    [Theory]
    [InlineData("BepInEx/plugins/Test/Test.dll")]
    [InlineData("SPT_Runtime/user/mods/Test/Test.dll")]
    public void AModInItsFolderIsEnabled(string file)
    {
        Place(file);

        Assert.Equal(RecordState.Enabled, StateOf(Record([file], "Test")));
    }

    [Theory]
    [InlineData("BepInEx/plugins/Test/Test.dll", "BepInEx/plugins.disabled/Test/Test.dll")]
    [InlineData("SPT_Runtime/user/mods/Test/Test.dll", "SPT_Runtime/user/mods.disabled/Test/Test.dll")]
    [InlineData("BepInEx/plugins/Test.dll", "BepInEx/plugins.disabled/Test.dll")]
    public void AModMovedAsideIsDisabled(string recorded, string onDisk)
    {
        Place(onDisk);

        Assert.Equal(RecordState.Disabled, StateOf(Record([recorded], "Test")));
    }

    [Fact]
    public void AModWithOneHalfStillLiveIsEnabled()
    {
        Place("BepInEx/plugins.disabled/Test/Test.dll");
        Place("SPT_Runtime/user/mods/Test/Test.dll");

        Assert.Equal(RecordState.Enabled, StateOf(Record(["BepInEx/plugins/Test/Test.dll", "SPT_Runtime/user/mods/Test/Test.dll"], "Test")));
    }

    [Fact]
    public void AModWithNoneOfItsFilesLeftIsNotOnDisk() =>
        Assert.Equal(RecordState.NotOnDisk, StateOf(Record(["BepInEx/plugins/Test/Test.dll"], "Test")));

    // Weekend Drops on the 4.1 server: only a file from beside BepInEx was left.
    [Fact]
    public void AFileLeftOutsideTheModFoldersDoesNotMakeItInstalled()
    {
        Place("manifest.sha256.json");

        Assert.Equal(RecordState.NotOnDisk, StateOf(Record(["BepInEx/plugins/Test/Test.dll", "manifest.sha256.json"], "Test")));
    }

    [Fact]
    public void AModWithNoFilesInAModFolderIsJudgedByTheFilesItHas()
    {
        var record = Record(["BepInEx/config/test.cfg"]);
        Assert.Equal(RecordState.NotOnDisk, StateOf(record));

        Place("BepInEx/config/test.cfg");
        Assert.Equal(RecordState.Enabled, StateOf(record));
    }

    [Theory]
    [InlineData("SPT/user/mods/Test/package.json", RecordState.Enabled)]
    [InlineData("BepInEx/plugins.disabled/Test/Test.dll", RecordState.Disabled)]
    [InlineData("BepInEx/plugins/Other/Other.dll", RecordState.NotOnDisk)]
    public void AModInstalledByHandIsFoundByItsFolderName(string onDisk, RecordState expected)
    {
        Place(onDisk);

        Assert.Equal(expected, StateOf(Record([], "Test")));
    }

    [Fact]
    public void ARecordThatNamesNothingCountsAsInstalled() =>
        Assert.Equal(RecordState.Enabled, StateOf(Record([])));
}
