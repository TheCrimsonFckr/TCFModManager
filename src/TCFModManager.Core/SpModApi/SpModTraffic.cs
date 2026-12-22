namespace TCFModManager.Core.SpModApi;

// What the app is asking sp-mod, so a background lookup can wait until nothing else is.
public sealed class SpModTraffic(TimeProvider? clock = null)
{
    private static readonly AsyncLocal<bool> InBackground = new();

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly object _lock = new();

    private int _asking;
    private DateTimeOffset _busyUntil;

    // Marks what it asks as a background lookup, which nothing waits for.
    public static async Task<T> BackgroundAsync<T>(Func<Task<T>> ask)
    {
        InBackground.Value = true;
        return await ask().ConfigureAwait(false);
    }

    // How long since anything else asked: zero while it is, less than zero during a wait sp-mod asked for.
    public TimeSpan QuietFor
    {
        get
        {
            lock (_lock) return _asking > 0 ? TimeSpan.Zero : _clock.GetUtcNow() - _busyUntil;
        }
    }

    public async Task WhenQuietAsync(TimeSpan quiet, CancellationToken ct = default)
    {
        while (quiet - QuietFor is var wait && wait > TimeSpan.Zero)
            await Task.Delay(wait, _clock, ct).ConfigureAwait(false);
    }

    internal async Task<T> TrackAsync<T>(Func<Task<T>> ask)
    {
        if (InBackground.Value) return await ask().ConfigureAwait(false);

        var limited = TimeSpan.Zero;
        lock (_lock) _asking++;
        try
        {
            return await ask().ConfigureAwait(false);
        }
        catch (SpModApiRateLimitedException ex)
        {
            limited = SpModRateLimit.WaitFor(ex);
            throw;
        }
        finally
        {
            lock (_lock)
            {
                _asking--;
                var until = _clock.GetUtcNow() + limited;
                if (until > _busyUntil) _busyUntil = until;
            }
        }
    }
}
