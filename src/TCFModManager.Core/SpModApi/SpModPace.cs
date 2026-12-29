namespace TCFModManager.Core.SpModApi;

// The limits on the requests of a minute (OPEN-107 Q1), where sp-mod blocks a connection for an hour past 100.
public static class SpModMinute
{
    // Automatic requests wait here.
    public const int AutomaticWaits = 50;

    // Every request waits here.
    public const int Waits = 80;
}

// The requests sent in the last 60 seconds, and how long the next one has to wait for its place.
internal sealed class SpModPace(TimeProvider clock)
{
    private static readonly TimeSpan Minute = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan ShortestWait = TimeSpan.FromMilliseconds(50);

    private readonly Lock _lock = new();
    private readonly Queue<DateTimeOffset> _sent = new();

    // Takes a place when fewer than limit are taken, and returns null. Otherwise how long until one is free.
    public TimeSpan? Take(int limit)
    {
        lock (_lock)
        {
            var now = Forget();
            if (_sent.Count < limit)
            {
                _sent.Enqueue(now);
                return null;
            }

            var wait = _sent.ElementAt(_sent.Count - limit) + Minute - now;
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
