using System.Diagnostics;

namespace TCFModManager.Core.Services;

//
// OPEN-88 stage 0: how long each step of one run of something took, for a Debug line.
//
public sealed class StepTimer
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly List<(string Step, double Ms)> _steps = [];
    private double _last;

    public IReadOnlyList<(string Step, double Ms)> Steps => _steps;

    public double TotalMs => _clock.Elapsed.TotalMilliseconds;

    public void Lap(string step)
    {
        var now = _clock.Elapsed.TotalMilliseconds;
        _steps.Add((step, now - _last));
        _last = now;
    }

    public override string ToString() =>
        $"{string.Join(", ", _steps.Select(s => $"{s.Step} {s.Ms:0}"))} (total {TotalMs:0} ms)";
}

//
// The same, summed over many runs of a poll and written as one Debug line per period.
//
public sealed class StepTotals(string area, string what, TimeSpan every)
{
    private readonly Dictionary<string, (double Total, double Max)> _steps = new(StringComparer.Ordinal);
    private readonly List<string> _order = [];
    private DateTime _since = DateTime.UtcNow;
    private int _count;
    private double _total;
    private double _max;

    public void Add(StepTimer timer)
    {
        var total = timer.TotalMs;
        _count++;
        _total += total;
        _max = Math.Max(_max, total);

        foreach (var (step, ms) in timer.Steps)
        {
            if (!_steps.TryGetValue(step, out var seen)) _order.Add(step);
            _steps[step] = (seen.Total + ms, Math.Max(seen.Max, ms));
        }

        var now = DateTime.UtcNow;
        if (now - _since < every) return;

        AppLog.Debug(area,
            $"{what}: {_count} run(s) in {(now - _since).TotalSeconds:0}s, average {_total / _count:0.0} ms, slowest {_max:0} ms; " +
            $"by step, average/slowest: {string.Join(", ", _order.Select(s => $"{s} {_steps[s].Total / _count:0.0}/{_steps[s].Max:0}"))}");

        _steps.Clear();
        _order.Clear();
        _since = now;
        _count = 0;
        _total = 0;
        _max = 0;
    }
}
