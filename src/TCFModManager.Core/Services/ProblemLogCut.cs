using System.Globalization;

namespace TCFModManager.Core.Services;

//
// One session's log, cut to a length worth sending while it is read, so only the lines that stay are
// ever held. It keeps the session's header and the newest lines. From the lines in between it keeps
// the warnings and errors, each with the exception under it, and what the app was doing when Debug
// mode was last turned on.
//
internal sealed class ProblemLogCut(int maxLines, int maxKept)
{
    private const int HeaderSearchLines = 20;
    private const int MinimumRulerLength = 10;
    private const string TimeFormat = "yyyy-MM-dd HH:mm:ss.fff";
    private const int AreaStart = 30;

    private sealed record Entry(long Number, List<string> Lines);

    // The most one exception may take of what is kept.
    private readonly int _maxEntry = Math.Max(1, maxKept / 5);

    private readonly List<string> _header = [];
    private readonly Queue<string> _end = new();

    private readonly Queue<Entry> _kept = new();
    private readonly List<Entry> _debugMode = [];
    private int _keptLines;
    private bool _keptAll = true;
    private Entry? _open;

    private bool _headerDone;
    private long _passed;

    public void Add(string line)
    {
        if (_header.Count == 0 && _end.Count == 0 && _passed == 0 && string.IsNullOrWhiteSpace(line)) return;

        if (!_headerDone)
        {
            _header.Add(line);
            FinishHeader(atEnd: false);
            return;
        }

        _end.Enqueue(line);
        if (_end.Count > Math.Max(1, maxLines - _header.Count)) Pass(_end.Dequeue());
    }

    public string? Text()
    {
        FinishHeader(atEnd: true);

        var end = _end.ToList();
        while (end.Count > 0 && string.IsNullOrWhiteSpace(end[^1])) end.RemoveAt(end.Count - 1);

        while (_passed > 0 && end.Count > 0 && _header.Count + 1 + end.Count > maxLines)
        {
            Pass(end[0]);
            end.RemoveAt(0);
        }

        if (_header.Count + end.Count == 0) return null;
        if (_passed == 0) return string.Join('\n', _header.Concat(end));

        var kept = Kept();
        var count = kept.Sum(e => e.Lines.Count);

        if (count == 0) return string.Join('\n', [.. _header, $"... {_passed} lines left out ...", .. end]);

        return string.Join('\n',
        [
            .. _header,
            $"... {_passed - count} lines left out here, apart from {(_keptAll ? "these" : "the newest")} warnings, errors and Debug mode lines ...",
            .. kept.SelectMany(e => e.Lines),
            "... nothing is left out after this ...",
            .. end,
        ]);
    }

    public static bool IsHeader(string first, string second) =>
        IsRuler(first)
        && second.StartsWith(SelfMod.Name + " ", StringComparison.Ordinal)
        && second.Contains(" started ", StringComparison.Ordinal);

    // The lines between two rulers at the start. Without them, what was read so far is ordinary lines.
    private void FinishHeader(bool atEnd)
    {
        if (_headerDone) return;

        var isHeader = _header.Count < 2 ? _header.Count == 1 && IsRuler(_header[0]) : IsHeader(_header[0], _header[1]);
        if (isHeader && _header.Count > 2 && IsRuler(_header[^1]))
        {
            _headerDone = true;
            return;
        }

        if (isHeader && !atEnd && _header.Count < HeaderSearchLines) return;

        _headerDone = true;
        var lines = _header.ToArray();
        _header.Clear();
        foreach (var line in lines) Add(line);
    }

    // A line that is no longer among the newest: kept if it matters, otherwise gone.
    private void Pass(string line)
    {
        _passed++;

        if (LevelAndArea(line) is not var (level, area))
        {
            if (_open is null || _open.Lines.Count >= _maxEntry) return;
            _open.Lines.Add(line);
            if (_debugMode.Contains(_open)) return;
            _keptLines++;
            Trim(maxKept);
            return;
        }

        _open = null;
        if (area == DebugModeState.Area)
        {
            if (line.Contains("] " + DebugModeState.TurnedOn, StringComparison.Ordinal)) _debugMode.Clear();
            _open = new Entry(_passed, [line]);
            _debugMode.Add(_open);
        }
        else if (level is "WARN" or "ERROR")
        {
            _open = new Entry(_passed, [line]);
            _kept.Enqueue(_open);
            _keptLines++;
            Trim(maxKept);
        }
    }

    // The oldest go first, each with everything under it.
    private void Trim(int lines)
    {
        while (_keptLines > lines && _kept.Count > 0)
        {
            _keptLines -= _kept.Dequeue().Lines.Count;
            _keptAll = false;
        }
    }

    private List<Entry> Kept()
    {
        Trim(Math.Max(0, maxKept - _debugMode.Sum(e => e.Lines.Count)));
        return [.. _kept.Concat(_debugMode).OrderBy(e => e.Number)];
    }

    // From a line as AppLog writes it. Null for a line under one, such as an exception's.
    internal static (string Level, string Area)? LevelAndArea(string line)
    {
        if (line.Length <= AreaStart || line[AreaStart] != '[') return null;
        if (!DateTime.TryParseExact(line.AsSpan(0, TimeFormat.Length), TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) return null;

        var close = line.IndexOf(']', AreaStart);
        return close < 0 ? null : (line[(TimeFormat.Length + 1)..(AreaStart - 1)].TrimEnd(), line[(AreaStart + 1)..close]);
    }

    private static bool IsRuler(string line) =>
        line.Length >= MinimumRulerLength && line.All(c => c == '=');
}
