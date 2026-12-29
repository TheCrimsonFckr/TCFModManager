using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

public sealed class ProblemLogTests : IDisposable
{
    private const string Ruler = "========================================================";

    private static readonly DateTime Today = new(2026, 11, 11, 21, 0, 0);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "problemlog-" + Guid.NewGuid().ToString("N"));

    public ProblemLogTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static string[] Header(string started) =>
    [
        "",
        Ruler,
        $"TCF Mod Manager 1.28.0-beta started {started}",
        "OS Microsoft Windows NT 10.0.26100.0 / .NET 9.0.10 / x64",
        @"Data folder: G:\SPT\TCFModManager\Data",
        "Log level: Info",
        Ruler,
    ];

    private void Write(DateTime day, params IEnumerable<string>[] parts) =>
        File.WriteAllText(
            Path.Combine(_dir, $"tcfmm-{day:yyyyMMdd}.log"),
            string.Join("\r\n", parts.SelectMany(p => p)) + "\r\n");

    [Fact]
    public void Only_the_last_session_in_the_file_is_read()
    {
        Write(Today, Header("2026-11-11 09:00:00"), ["INFO first session"], Header("2026-11-11 20:00:00"), ["INFO second session"]);

        var log = ProblemLog.ReadLatestSession(_dir, Today);

        Assert.Equal(
            string.Join('\n', Header("2026-11-11 20:00:00").Skip(1).Append("INFO second session")),
            log);
    }

    [Fact]
    public void A_session_that_ran_past_midnight_starts_in_the_previous_file()
    {
        Write(Today.AddDays(-1), Header("2026-11-10 08:00:00"), ["INFO old"], Header("2026-11-10 23:00:00"), ["INFO before midnight"]);
        Write(Today, ["INFO after midnight"]);

        var log = ProblemLog.ReadLatestSession(_dir, Today)!;

        Assert.StartsWith(Ruler + "\nTCF Mod Manager 1.28.0-beta started 2026-11-10 23:00:00\n", log);
        Assert.EndsWith(Ruler + "\nINFO before midnight\nINFO after midnight", log);
        Assert.DoesNotContain("INFO old", log);
    }

    [Fact]
    public void A_session_left_running_for_days_goes_back_to_its_header()
    {
        Write(Today.AddDays(-3), Header("2026-11-08 12:00:00"), ["INFO day one"]);
        Write(Today.AddDays(-2), ["INFO day two"]);
        Write(Today, ["INFO day four"]);

        var log = ProblemLog.ReadLatestSession(_dir, Today)!;

        Assert.Contains("started 2026-11-08 12:00:00", log);
        Assert.EndsWith("INFO day one\nINFO day two\nINFO day four", log);
    }

    [Fact]
    public void Files_dated_after_now_and_other_files_are_ignored()
    {
        Write(Today, Header("2026-11-11 20:00:00"), ["INFO today"]);
        Write(Today.AddDays(1), Header("2026-11-12 08:00:00"), ["INFO tomorrow"]);
        File.WriteAllText(Path.Combine(_dir, "tcfmm-notadate.log"), "INFO junk");
        File.WriteAllText(Path.Combine(_dir, "verbose"), "");

        var log = ProblemLog.ReadLatestSession(_dir, Today)!;

        Assert.EndsWith("INFO today", log);
        Assert.DoesNotContain("tomorrow", log);
        Assert.DoesNotContain("junk", log);
    }

    [Fact]
    public void A_long_session_keeps_its_header_and_the_newest_lines()
    {
        var lines = Enumerable.Range(1, 100).Select(i => $"INFO line {i:D3}").ToArray();
        Write(Today, Header("2026-11-11 20:00:00"), lines);

        var log = ProblemLog.ReadLatestSession(_dir, Today, maxLines: 20)!.Split('\n');

        Assert.Equal(20, log.Length);
        Assert.Equal(Header("2026-11-11 20:00:00").Skip(1), log.Take(6));
        Assert.Equal("... 87 lines left out ...", log[6]);
        Assert.Equal(lines[^13..], log[7..]);
    }

    [Fact]
    public void A_session_within_the_cap_is_left_whole()
    {
        Write(Today, Header("2026-11-11 20:00:00"), ["INFO a", "INFO b"]);

        var log = ProblemLog.ReadLatestSession(_dir, Today, maxLines: 8)!;

        Assert.DoesNotContain("left out", log);
        Assert.EndsWith("INFO a\nINFO b", log);
    }

    [Fact]
    public void A_file_still_open_for_writing_can_be_read()
    {
        var file = Path.Combine(_dir, $"tcfmm-{Today:yyyyMMdd}.log");
        using var writer = new StreamWriter(new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.ReadWrite));
        writer.Write(string.Join("\r\n", Header("2026-11-11 20:00:00").Append("INFO live")) + "\r\n");
        writer.Flush();

        var log = ProblemLog.ReadLatestSession(_dir, Today);

        Assert.EndsWith("INFO live", log);
    }

    [Fact]
    public void The_previous_session_ends_where_the_current_one_starts()
    {
        Write(Today, Header("2026-11-11 09:00:00"), ["INFO first session", "ERROR it crashed"], Header("2026-11-11 20:00:00"), ["INFO second session"]);

        var log = ProblemLog.ReadLatestSession(_dir, Today, sessionsBack: 1)!;

        Assert.StartsWith(Ruler + "\nTCF Mod Manager 1.28.0-beta started 2026-11-11 09:00:00\n", log);
        Assert.EndsWith("INFO first session\nERROR it crashed", log);
        Assert.DoesNotContain("second session", log);
    }

    [Fact]
    public void The_previous_session_can_be_in_an_earlier_file()
    {
        Write(Today.AddDays(-2), Header("2026-11-09 22:00:00"), ["INFO crashed session"]);
        Write(Today, Header("2026-11-11 08:00:00"), ["INFO this session"]);

        var log = ProblemLog.ReadLatestSession(_dir, Today, sessionsBack: 1)!;

        Assert.Contains("started 2026-11-09 22:00:00", log);
        Assert.EndsWith("INFO crashed session", log);
        Assert.DoesNotContain("this session", log);
    }

    [Fact]
    public void Without_a_previous_session_there_is_no_previous_log()
    {
        Write(Today, Header("2026-11-11 08:00:00"), ["INFO this session"]);
        Assert.Null(ProblemLog.ReadLatestSession(_dir, Today, sessionsBack: 1));

        Write(Today, ["INFO no session at all"]);
        Assert.Null(ProblemLog.ReadLatestSession(_dir, Today, sessionsBack: 1));
    }

    [Fact]
    public void A_previous_session_whose_start_was_cleared_gives_what_is_left()
    {
        Write(Today.AddDays(-2), ["INFO day nine"]);
        Write(Today, ["ERROR it crashed"], Header("2026-11-11 20:00:00"), ["INFO this session"]);

        Assert.Equal("INFO day nine\nERROR it crashed", ProblemLog.ReadLatestSession(_dir, Today, sessionsBack: 1));
        Assert.Null(ProblemLog.ReadLatestSession(_dir, Today, sessionsBack: 2));
    }

    private static string Line(int second, LogLevel level, string message, string area = "Http") =>
        AppLog.Line(new DateTime(2026, 11, 11, 20, 0, 0).AddSeconds(second), level, area, message);

    private static IEnumerable<string> Chatter(int from, int count) =>
        Enumerable.Range(from, count).Select(i => Line(i, i % 2 == 0 ? LogLevel.Debug : LogLevel.Info, $"line {i}"));

    [Fact]
    public void A_cut_log_keeps_the_warnings_and_errors_with_their_exceptions()
    {
        var error = Line(11, LogLevel.Error, "it broke");
        var warning = Line(30, LogLevel.Warn, "429");
        string[] end = [.. Chatter(100, 40)];
        Write(Today, Header("2026-11-11 20:00:00"),
            Chatter(0, 10), [error, "System.IO.IOException: in use", "   at Somewhere()"], Chatter(12, 10), [warning], Chatter(31, 9), ["under an ordinary line"], end);

        var log = ProblemLog.ReadLatestSession(_dir, Today, maxLines: 20)!.Split('\n');

        Assert.Equal(Header("2026-11-11 20:00:00").Skip(1), log.Take(6));
        Assert.Equal(
            [
                "... 57 lines left out here, apart from these warnings, errors and Debug mode lines ...",
                error, "System.IO.IOException: in use", "   at Somewhere()", warning,
                "... nothing is left out after this ...",
            ],
            log[6..12]);
        Assert.Equal(end[^13..], log[12..]);
    }

    [Fact]
    public void An_error_in_the_part_that_stays_is_not_repeated()
    {
        var error = Line(200, LogLevel.Error, "it broke");
        Write(Today, Header("2026-11-11 20:00:00"), Chatter(0, 50), [error, "   at Somewhere()"]);

        var log = ProblemLog.ReadLatestSession(_dir, Today, maxLines: 20)!;

        Assert.Single(log.Split('\n'), error);
        Assert.Contains("... 39 lines left out ...", log);
        Assert.EndsWith(error + "\n   at Somewhere()", log);
    }

    [Fact]
    public void With_too_many_the_oldest_go_first_each_with_its_exception()
    {
        string[] Broken(int second) => [Line(second, LogLevel.Error, $"broke {second}"), "Exception", "   at One()"];
        Write(Today, Header("2026-11-11 20:00:00"), Enumerable.Range(1, 6).SelectMany(Broken), Chatter(10, 30));

        var log = ProblemLog.ReadLatestSession(_dir, Today, maxLines: 20, maxKept: 16)!.Split('\n');

        Assert.Equal("... 20 lines left out here, apart from the newest warnings, errors and Debug mode lines ...", log[6]);
        Assert.Equal(Enumerable.Range(2, 5).SelectMany(Broken), log[7..22]);
        Assert.Equal("... nothing is left out after this ...", log[22]);
    }

    [Fact]
    public void One_long_exception_does_not_push_out_the_rest()
    {
        var early = Line(1, LogLevel.Warn, "429");
        string[] broken = [Line(2, LogLevel.Error, "broke"), .. Enumerable.Range(1, 200).Select(i => $"   at Frame{i}()")];
        Write(Today, Header("2026-11-11 20:00:00"), [early], broken, Chatter(10, 30));

        var log = ProblemLog.ReadLatestSession(_dir, Today, maxLines: 20, maxKept: 50)!.Split('\n');

        Assert.Equal([early, .. broken[..10], "... nothing is left out after this ..."], log[7..19]);
    }

    [Fact]
    public void The_last_Debug_mode_block_is_kept_whatever_else_there_is()
    {
        string Block(int second, string text) => Line(second, LogLevel.Info, text, DebugModeState.Area);
        string[] first = [Block(1, DebugModeState.TurnedOn + ": first"), Block(2, "mod catalog: first")];
        string[] second = [Block(5, DebugModeState.TurnedOn + ": second"), Block(6, "mod catalog: second"), Line(7, LogLevel.Error, "couldn't", DebugModeState.Area), "   at State()"];
        Write(Today, Header("2026-11-11 20:00:00"),
            first, [Block(3, "turned off in Options")], second,
            Enumerable.Range(10, 300).Select(i => Line(i, LogLevel.Warn, $"warning {i}")), Chatter(400, 30));

        var log = ProblemLog.ReadLatestSession(_dir, Today, maxLines: 20, maxKept: 10)!.Split('\n');

        Assert.Equal(second, log[7..11]);
        Assert.Equal(Enumerable.Range(304, 6).Select(i => Line(i, LogLevel.Warn, $"warning {i}")), log[11..17]);
        Assert.Equal("... nothing is left out after this ...", log[17]);
        Assert.DoesNotContain(log, l => l.Contains("first") || l.Contains("turned off"));
    }

    [Fact]
    public void A_line_is_read_back_as_the_log_writes_it()
    {
        Assert.Equal(("WARN", "Http"), ProblemLogCut.LevelAndArea(Line(1, LogLevel.Warn, "a [b] c")));
        Assert.Equal(("ERROR", "App"), ProblemLogCut.LevelAndArea(Line(1, LogLevel.Error, "x", "App")));
        Assert.Null(ProblemLogCut.LevelAndArea("   at TCFModManager.Core.Services.Thing.Do[T](String a) in Thing.cs:line 4"));
        Assert.Null(ProblemLogCut.LevelAndArea("System.Exception: 26-12-29 WARN [Http] no"));
        Assert.Null(ProblemLogCut.LevelAndArea(""));
    }

    [Fact]
    public async Task Flushing_while_lines_are_written_loses_none()
    {
        var mark = Guid.NewGuid().ToString("N");

        await Task.WhenAll(
            Task.Run(() => { for (var i = 0; i < 4000; i++) AppLog.Info("FlushTest", $"{mark} {i:D4}"); }),
            Task.Run(() => { for (var i = 0; i < 200; i++) AppLog.Flush(); }));

        string[] Written()
        {
            AppLog.Flush();
            using var stream = new FileStream(AppLog.CurrentFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return [.. reader.ReadToEnd().Split('\n').Where(l => l.Contains(mark)).Select(l => l.Trim()[^4..])];
        }

        var written = Written();
        for (var i = 0; i < 50 && written.Length < 4000; i++)
        {
            await Task.Delay(50);
            written = Written();
        }

        Assert.Equal(Enumerable.Range(0, 4000).Select(i => i.ToString("D4")), written);
    }

    [Fact]
    public void No_folder_or_no_files_means_no_log()
    {
        Assert.Null(ProblemLog.ReadLatestSession(Path.Combine(_dir, "missing"), Today));
        Assert.Null(ProblemLog.ReadLatestSession(_dir, Today));

        Write(Today, ["", "  "]);
        Assert.Null(ProblemLog.ReadLatestSession(_dir, Today));
    }
}
