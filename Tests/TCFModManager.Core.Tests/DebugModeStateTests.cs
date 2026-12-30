using TCFModManager.Core.Services;
using TCFModManager.Core.SpModApi;
using Xunit;

namespace TCFModManager.Core.Tests;

// OPEN-104 D4 and D5: what the log says when Debug mode is turned on, and how it was turned on.
public class DebugModeStateTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 29, 10, 24, 5, TimeSpan.Zero);

    private static readonly string AtText = At.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");

    private static DebugModeState State() => new()
    {
        AppVersion = "2.1.0",
        SptVersion = "4.1.6",
        System = "Microsoft Windows NT 10.0.26100.0",
        Catalog = new DebugModeRead { Held = 2009, IsLoaded = true, LastRead = At },
        Addons = new DebugModeRead { Held = 197, IsLoaded = true, LastRead = At },
        Requests = new SpModRecentRequests(0, 0, []),
    };

    [Fact]
    public void AnIdleAppIsFiveLines()
    {
        Assert.Equal(
            [
                "turned on in Options: TCF Mod Manager 2.1.0, SPT 4.1.6, Microsoft Windows NT 10.0.26100.0",
                $"mod catalog: 2009 held, not reading, last read {AtText}",
                $"addons: 197 held, not reading, last read {AtText}",
                "sp-mod: not paused, sent 0 in 10 s, 0 in 60 s",
                "downloads: 0 unfinished",
            ],
            State().Lines());
    }

    [Fact]
    public void RequestsSwitchedOffAreSaidFirst()
    {
        Assert.Equal("sp-mod: requests switched off, not paused, sent 0 in 10 s, 0 in 60 s", (State() with { SpModIsOff = true }).Lines()[3]);
    }

    [Fact]
    public void AStuckAppSaysWhatItIsWaitingFor()
    {
        var lines = (State() with
        {
            SptVersion = null,
            Wine = "Wine 10.0 on Linux",
            Catalog = new DebugModeRead { Held = 0, IsReading = true, Done = 600, Total = 2009, WaitingFor = TimeSpan.FromSeconds(43) },
            Addons = new DebugModeRead { Held = 197, IsLoaded = true, IsReading = true, LastRead = At },
            QueuePaused = true,
            Downloads =
            [
                new("ORBIT", "2.1.0", "Downloading", 0.426, null),
                new("Gravity", "1.4.0", "Pending", 0, "sp-mod asked us to slow down\r\ncarrying on in 40s"),
            ],
            SpModPausedUntil = At,
            Requests = new SpModRecentRequests(2, 9, [new("mods", 7), new("addons", 2)]),
        }).Lines();

        Assert.Equal(
            [
                "turned on in Options: TCF Mod Manager 2.1.0, SPT not found, Microsoft Windows NT 10.0.26100.0, Wine 10.0 on Linux",
                "mod catalog: 0 held, reading 600 of 2009, waiting 43 s for sp-mod, last read never",
                $"addons: 197 held, reading now, last read {AtText}",
                $"sp-mod: paused until {AtText}, sent 2 in 10 s, 9 in 60 s (mods 7, addons 2)",
                "downloads: 2 unfinished, queue paused",
                "  ORBIT 2.1.0: Downloading, 43%",
                "  Gravity 1.4.0: Pending, 0%, \"sp-mod asked us to slow down carrying on in 40s\"",
            ],
            lines);
    }

    [Fact]
    public void ACatalogThatNeverLoadedSaysSo()
    {
        var lines = (State() with { Catalog = new DebugModeRead { Held = 0 }, Addons = new DebugModeRead { Held = 0, IsReading = true, Done = 0 } }).Lines();

        Assert.Equal("mod catalog: 0 held, not loaded, last read never", lines[1]);
        Assert.Equal("addons: 0 held, reading 0 of ?, last read never", lines[2]);
    }

    [Theory]
    [InlineData(DebugModeState.MaxDownloads, 5 + DebugModeState.MaxDownloads, null)]
    [InlineData(DebugModeState.MaxDownloads + 150, 6 + DebugModeState.MaxDownloads, "  and 150 more")]
    public void ALongQueueIsCut(int downloads, int expected, string? last)
    {
        var lines = (State() with
        {
            Downloads = [.. Enumerable.Range(1, downloads).Select(i => new DebugModeDownload($"Mod {i}", "1.0.0", "Pending", 0, null))],
        }).Lines();

        Assert.Equal(expected, lines.Count);
        Assert.Equal($"downloads: {downloads} unfinished", lines[4]);
        if (last is not null) Assert.Equal(last, lines[^1]);
    }

    [Theory]
    [InlineData(false, false, LogLevel.Info, "Info")]
    [InlineData(true, false, LogLevel.Debug, "Debug (Debug mode in Options)")]
    [InlineData(false, true, LogLevel.Debug, "Debug (a file named verbose)")]
    [InlineData(true, true, LogLevel.Debug, "Debug (a file named verbose)")]
    public void TheHeaderSaysHowDebugWasTurnedOn(bool debugMode, bool fromFile, LogLevel level, string text)
    {
        Assert.Equal(level, AppLog.LevelFor(debugMode, fromFile));
        Assert.Equal(text, AppLog.LevelText(debugMode, fromFile));
    }
}
