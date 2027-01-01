namespace TCFModManager.Core.SpModApi;

// The limits on the requests of a minute (OPEN-107 Q1, Q12 and Q15), where sp-mod blocks a connection for an hour
// past 50: this copy of the app's, and those of every other copy it knows of on the connection.
public static class SpModMinute
{
    // Automatic requests wait here.
    public const int AutomaticWaits = 25;

    // Every request waits here.
    public const int Waits = 40;
}

// The requests sent in the last 60 seconds, and how long the next one has to wait for its place.
// others are the requests of other copies in the last minute, and when each lot is a minute old.
internal sealed class SpModPace(TimeProvider clock, Func<IReadOnlyList<(DateTimeOffset LeavesAt, int Count)>> others)
{
    private static readonly TimeSpan Minute = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan ShortestWait = TimeSpan.FromMilliseconds(50);

    private readonly Lock _lock = new();
    private readonly Queue<DateTimeOffset> _sent = new();

    // Takes a place when fewer than limit are taken, and returns null. Otherwise how long until one is free.
    public TimeSpan? Take(int limit)
    {
        var theirs = others();

        lock (_lock)
        {
            var now = Forget();
            var over = _sent.Count + theirs.Sum(t => t.Count) - limit;
            if (over < 0)
            {
                _sent.Enqueue(now);
                return null;
            }

            var wait = ShortestWait;
            foreach (var (leavesAt, count) in _sent.Select(at => (LeavesAt: at + Minute, Count: 1)).Concat(theirs).OrderBy(p => p.LeavesAt))
            {
                wait = leavesAt - now;
                over -= count;
                if (over < 0) break;
            }

            return wait > ShortestWait ? wait : ShortestWait;
        }
    }

    public int Count
    {
        get
        {
            lock (_lock)
            {
                Forget();
                return _sent.Count;
            }
        }
    }

    // Counts a request that can't wait.
    public void Add()
    {
        lock (_lock) _sent.Enqueue(Forget());
    }

    // A time still to come is from before the PC's clock was put back.
    private DateTimeOffset Forget()
    {
        var now = clock.GetUtcNow();
        while (_sent.TryPeek(out var oldest) && (now - oldest >= Minute || oldest > now)) _sent.Dequeue();
        return now;
    }
}
