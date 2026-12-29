namespace TCFModManager.Core.SpModApi;

// How many requests went out in a stretch of time, and the lowest x-ratelimit-remaining sp-mod sent.
public sealed record SpModRequestSummary(
    int Total, DateTimeOffset First, DateTimeOffset Last, int BusiestMinute, int? LowestRemaining);

// The requests of the last 10 and 60 seconds, the 60 by endpoint with the biggest first.
public sealed record SpModRecentRequests(int InTenSeconds, int InSixtySeconds, IReadOnlyList<KeyValuePair<string, int>> ByEndpoint);

// Counts the API requests this app sends, over the 10 and 60 seconds sp-mod's limits go by.
public sealed class SpModRequestCount(TimeProvider clock)
{
    private static readonly TimeSpan TenSeconds = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan SixtySeconds = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan SummaryEvery = TimeSpan.FromHours(1);

    private const string ApiRoot = "/api/v0/";

    private readonly object _lock = new();
    private readonly Queue<(DateTimeOffset At, string Endpoint)> _recent = new();

    private int _total;
    private DateTimeOffset _first;
    private DateTimeOffset _last;
    private int _busiest;
    private int? _lowestRemaining;

    // Counts a request to path. Returns the stretch before it once that is an hour old.
    public SpModRequestSummary? Sent(string path)
    {
        lock (_lock)
        {
            var now = clock.GetUtcNow();
            var finished = _total > 0 && now - _first >= SummaryEvery ? TakeLocked() : null;

            Forget(now);
            _recent.Enqueue((now, EndpointOf(path)));

            if (_total++ == 0) _first = now;
            _last = now;
            _busiest = Math.Max(_busiest, _recent.Count);
            return finished;
        }
    }

    public void Remaining(int remaining)
    {
        lock (_lock) _lowestRemaining = Math.Min(_lowestRemaining ?? remaining, remaining);
    }

    public SpModRecentRequests Recent()
    {
        lock (_lock)
        {
            var now = clock.GetUtcNow();
            Forget(now);

            return new SpModRecentRequests(
                _recent.Count(r => now - r.At < TenSeconds),
                _recent.Count,
                [.. _recent
                    .GroupBy(r => r.Endpoint, StringComparer.Ordinal)
                    .Select(g => KeyValuePair.Create(g.Key, g.Count()))
                    .OrderByDescending(e => e.Value)
                    .ThenBy(e => e.Key, StringComparer.Ordinal)]);
        }
    }

    // What has been counted since the last summary, or null when nothing has.
    public SpModRequestSummary? Take()
    {
        lock (_lock) return _total > 0 ? TakeLocked() : null;
    }

    private SpModRequestSummary TakeLocked()
    {
        var summary = new SpModRequestSummary(_total, _first, _last, _busiest, _lowestRemaining);
        _total = 0;
        _busiest = 0;
        _lowestRemaining = null;
        return summary;
    }

    private void Forget(DateTimeOffset now)
    {
        while (_recent.TryPeek(out var oldest) && now - oldest.At >= SixtySeconds) _recent.Dequeue();
    }

    // "/api/v0/mod/2945/versions/7/file-tree" is mod/versions/file-tree: the path without its ids.
    internal static string EndpointOf(string path)
    {
        var parts = (path.StartsWith(ApiRoot, StringComparison.Ordinal) ? path[ApiRoot.Length..] : path)
            .Split('/', StringSplitOptions.RemoveEmptyEntries);

        if (parts is not ["mod" or "addon", _, ..]) return string.Join('/', parts);

        return string.Join('/', parts.Where((_, i) => i != 1 && !(i == 3 && parts[2] == "versions")));
    }
}
