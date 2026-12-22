using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

public class BetaLeftoversTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "betaleftovers-" + Guid.NewGuid().ToString("N"));

    private string Staging => Path.Combine(_root, "staging");

    private string Data => Path.Combine(_root, "data");

    public BetaLeftoversTests() => Directory.CreateDirectory(Data);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }

        GC.SuppressFinalize(this);
    }

    private string Backups(string name) => Directory.CreateDirectory(Path.Combine(Data, "backups", name)).FullName;

    [Fact]
    public void RemovesAnEmptyStagingFolder()
    {
        Directory.CreateDirectory(Staging);

        Assert.Single(BetaLeftovers.Tidy(Staging, Data));
        Assert.False(Directory.Exists(Staging));
    }

    [Fact]
    public void KeepsAStagingFolderWithSomethingInIt()
    {
        Directory.CreateDirectory(Staging);
        File.WriteAllText(Path.Combine(Staging, "mod.zip"), "");

        Assert.Empty(BetaLeftovers.Tidy(Staging, Data));
        Assert.True(File.Exists(Path.Combine(Staging, "mod.zip")));
    }

    [Fact]
    public void RemovesBothNamesOfTheOldNotificationBackups()
    {
        File.WriteAllText(Path.Combine(Backups("update_notifications.json"), "1.json"), "{}");
        File.WriteAllText(Path.Combine(Backups("updateNotifications.json"), "2.json"), "{}");

        Assert.Equal(2, BetaLeftovers.Tidy(Staging, Data).Count);
        Assert.False(Directory.Exists(Path.Combine(Data, "backups", "update_notifications.json")));
        Assert.False(Directory.Exists(Path.Combine(Data, "backups", "updateNotifications.json")));
    }

    [Fact]
    public void LeavesOtherBackupsAlone()
    {
        var lists = Backups("modLists.json");
        File.WriteAllText(Path.Combine(lists, "1.json"), "{}");

        Assert.Empty(BetaLeftovers.Tidy(Staging, Data));
        Assert.True(File.Exists(Path.Combine(lists, "1.json")));
    }
}
