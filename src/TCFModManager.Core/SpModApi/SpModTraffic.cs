namespace TCFModManager.Core.SpModApi;

//
// What the app is asking sp-mod, so a background lookup can wait until nothing else is, and the pause
// sp-mod last asked for (429), which everything keeps to: until it ends a request fails at once
// without being sent.
//
public sealed class SpModTraffic(TimeProvider? clock = null)
{
    private static readonly AsyncLocal<bool> InBackground = new();
    private static readonly AsyncLocal<Pass?> Press = new();

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly object _lock = new();

    private int _asking;
    private DateTimeOffset _busyUntil;
    private DateTimeOffset _pausedUntil;
    private DateTimeOffset _lastLetThrough;

    // How often a press may ask during a pause.
    private static readonly TimeSpan LetThroughEvery = TimeSpan.FromMinutes(1);

    private sealed class Pass
    {
        private int _used;

        public bool Use() => Interlocked.Exchange(ref _used, 1) == 0;
    }

    internal TimeProvider Clock => _clock;

    public SpModRequestCount Requests { get; } = new(clock ?? TimeProvider.System);

    // When sp-mod takes requests again, or null when it isn't pausing them.
    public DateTimeOffset? PausedUntil
    {
        get
        {
            lock (_lock) return _pausedUntil > _clock.GetUtcNow() ? _pausedUntil : null;
        }
    }

    // Marks what it asks as a background lookup, which nothing waits for.
    public static async Task<T> BackgroundAsync<T>(Func<Task<T>> ask)
    {
        InBackground.Value = true;
        return await ask().ConfigureAwait(false);
    }

    //
    // For a button that asks sp-mod: the first request of it goes out even during a pause, as the
    // connection may have changed since - once a minute at most. An answer ends the pause; a refusal
    // leaves the rest unsent.
    //
    public static async Task<T> AskAnywayAsync<T>(Func<Task<T>> ask)
    {
        var pass = new Pass();
        Press.Value = pass;
        try
        {
            return await ask();
        }
        finally
        {
            pass.Use();
        }
    }

    // How long since anything else asked: zero while it is, less than zero during a pause sp-mod asked for.
    public TimeSpan QuietFor
    {
        get
        {
            lock (_lock)
            {
                if (_asking > 0) return TimeSpan.Zero;
                return _clock.GetUtcNow() - (_pausedUntil > _busyUntil ? _pausedUntil : _busyUntil);
            }
        }
    }

    public async Task WhenQuietAsync(TimeSpan quiet, CancellationToken ct = default)
    {
        while (quiet - QuietFor is var wait && wait > TimeSpan.Zero)
            await Task.Delay(wait, _clock, ct).ConfigureAwait(false);
    }

    internal async Task<T> TrackAsync<T>(Func<Task<T>> ask)
    {
        var pause = PausedUntil;
        if (pause is { } until && !LetsThrough())
        {
            var left = Math.Max(1, Math.Ceiling((until - _clock.GetUtcNow()).TotalSeconds));
            throw new SpModApiRateLimitedException(null, $"not asked, sp-mod paused requests until {until.ToLocalTime():HH:mm:ss}", TimeSpan.FromSeconds(left))
            {
                Until = until,
                NotSent = true,
            };
        }

        var counts = !InBackground.Value;
        if (counts) lock (_lock) _asking++;
        try
        {
            var answer = await ask().ConfigureAwait(false);
            if (pause is not null) EndPause(pause.Value);
            return answer;
        }
        catch (SpModApiRateLimitedException ex) when (ex.Until is { } next)
        {
            lock (_lock)
                if (pause is not null || next > _pausedUntil) _pausedUntil = next;
            throw;
        }
        finally
        {
            if (counts)
            {
                lock (_lock)
                {
                    _asking--;
                    _busyUntil = _clock.GetUtcNow();
                }
            }
        }
    }

    private bool LetsThrough()
    {
        if (Press.Value is not { } pass) return false;

        lock (_lock)
        {
            var now = _clock.GetUtcNow();
            if (now - _lastLetThrough < LetThroughEvery || !pass.Use()) return false;
            _lastLetThrough = now;
            return true;
        }
    }

    private void EndPause(DateTimeOffset pause)
    {
        lock (_lock)
            if (_pausedUntil == pause) _pausedUntil = default;
    }
}
