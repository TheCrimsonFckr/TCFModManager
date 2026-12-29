using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

// OPEN-104 D6: old logs also go when the day changes, not only at start.
public sealed class AppLogPruneTests : IDisposable
{
    private static readonly DateTime Today = new(2026, 12, 29, 0, 0, 5);

    private readonly string _dir = Directory.CreateTempSubdirectory("tcfmm-prune-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Log(string name, DateTime written)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, "");
        File.SetLastWriteTime(path, written);
        return path;
    }

    private static int Day(DateTime time) => DateOnly.FromDateTime(time).DayNumber;

    [Fact]
    public void OldLogsGoOnceWhenTheDayChanges()
    {
        var old = Log("tcfmm-20261221.log", Today.AddDays(-8));
        var kept = Log("tcfmm-20261222.log", Today.AddDays(-6));
        var other = Log("last-crash.txt", Today.AddDays(-30));
        var prunedOn = Day(Today.AddDays(-1));

        AppLog.PruneOnNewDay(_dir, Today, ref prunedOn);

        Assert.False(File.Exists(old));
        Assert.True(File.Exists(kept));
        Assert.True(File.Exists(other));
        Assert.Equal(Day(Today), prunedOn);

        var later = Log("tcfmm-20261220.log", Today.AddDays(-9));
        AppLog.PruneOnNewDay(_dir, Today.AddHours(5), ref prunedOn);
        Assert.True(File.Exists(later));
    }

    [Fact]
    public void NothingGoesBeforeTheLogHasStarted()
    {
        var old = Log("tcfmm-20261201.log", Today.AddDays(-28));
        var prunedOn = 0;

        AppLog.PruneOnNewDay(_dir, Today, ref prunedOn);

        Assert.True(File.Exists(old));
        Assert.Equal(0, prunedOn);
    }

    [Fact]
    public void AMissingFolderIsNotAProblem()
    {
        var prunedOn = Day(Today.AddDays(-1));

        AppLog.PruneOnNewDay(Path.Combine(_dir, "gone"), Today, ref prunedOn);

        Assert.Equal(Day(Today), prunedOn);
    }
}
