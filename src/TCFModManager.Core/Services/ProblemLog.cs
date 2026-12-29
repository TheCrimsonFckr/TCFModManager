using System.Globalization;
using System.Text;

namespace TCFModManager.Core.Services;

public static class ProblemLog
{
    public const int MaxLines = 5000;

    // How many lines of warnings, errors and the Debug mode block a cut log keeps from the part left out.
    public const int MaxKeptLines = 500;

    private const string FilePattern = "tcfmm-*.log";

    public static string? ReadCurrentSession()
    {
        AppLog.Flush();
        return ReadLatestSession(AppLog.Directory, DateTime.Now);
    }

    public static string? ReadPreviousSession()
    {
        AppLog.Flush();
        return ReadLatestSession(AppLog.Directory, DateTime.Now, sessionsBack: 1);
    }

    public static string? ReadLatestSession(
        string directory, DateTime now, int maxLines = MaxLines, int sessionsBack = 0, int maxKept = MaxKeptLines)
    {
        List<string> files;
        try
        {
            files = Directory.EnumerateFiles(directory, FilePattern)
                .Where(file => DateOf(file) is { } date && date <= now.Date)
                .OrderBy(file => Path.GetFileName(file), StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        if (Bounds(files, sessionsBack) is not var (start, end)) return null;

        var cut = new ProblemLogCut(maxLines, maxKept);
        for (var i = start.File; i < files.Count && (end is null || i <= end.Value.File); i++)
        {
            var index = 0;
            foreach (var line in ReadLines(files[i]))
            {
                if (end is { } stop && i == stop.File && index >= stop.Line) break;
                if (i > start.File || index >= start.Line) cut.Add(line);
                index++;
            }
        }

        return cut.Text();
    }

    //
    // Where the session starts and where the next one does. A session whose start went with the old
    // logs begins with the first line there is. Null when there is nothing before the next session.
    //
    private static ((int File, int Line) Start, (int File, int Line)? End)? Bounds(List<string> files, int sessionsBack)
    {
        var starts = new List<(int File, int Line)>();
        for (var i = files.Count - 1; i >= 0 && starts.Count <= sessionsBack; i--)
        {
            var file = i;
            starts.AddRange(Headers(files[i]).Select(line => (file, line)).Reverse());
        }

        if (starts.Count < sessionsBack) return null;

        return (
            starts.Count > sessionsBack ? starts[sessionsBack] : (0, 0),
            sessionsBack > 0 ? starts[sessionsBack - 1] : null);
    }

    private static List<int> Headers(string file)
    {
        var headers = new List<int>();
        string? previous = null;
        var index = 0;
        foreach (var line in ReadLines(file))
        {
            if (previous is not null && ProblemLogCut.IsHeader(previous, line)) headers.Add(index - 1);
            previous = line;
            index++;
        }

        return headers;
    }

    private static DateTime? DateOf(string file)
    {
        var name = Path.GetFileNameWithoutExtension(file);
        return name.Length == "tcfmm-yyyyMMdd".Length
            && DateTime.TryParseExact(name["tcfmm-".Length..], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                ? date
                : null;
    }

    // As far as it can be read: a file that can't be opened, or fails part way, gives what it has.
    private static IEnumerable<string> ReadLines(string file)
    {
        StreamReader reader;
        try
        {
            reader = new StreamReader(
                new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1 << 16), Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            yield break;
        }

        using (reader)
        {
            while (true)
            {
                string? line;
                try
                {
                    line = reader.ReadLine();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    yield break;
                }

                if (line is null) yield break;
                yield return line;
            }
        }
    }
}
