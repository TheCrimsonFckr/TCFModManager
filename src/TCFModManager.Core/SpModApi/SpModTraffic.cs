using TCFModManager.Core.Services;

namespace TCFModManager.Core.SpModApi;

//
// What the app is asking sp-mod, so a background lookup can wait until nothing else is, and the pause
// sp-mod last asked for (429, or a 403 for everything), which everything keeps to: until it ends a
// request fails at once without being sent. The app's own limits on a day's requests hold them back
// the same way, see SpModBudget. Those on a minute's only make them wait, see SpModMinute. While
// requests are switched off nothing gets through, a press included, see StopWhenOff.
//
public sealed class SpModTraffic
{
    private static readonly AsyncLocal<bool> InBackground = new();
    private static readonly AsyncLocal<bool> Automatic = new();
    private static readonly AsyncLocal<Pass?> Press = new();

    private readonly TimeProvider _clock;
    private readonly SpModPace _pace;
    private readonly object _lock = new();

    private int _asking;
    private DateTimeOffset _busyUntil;
    private DateTimeOffset _pausedUntil;
    private SpModHold _pausedFor;
    private DateTimeOffset _lastLetThrough;
    private DateTimeOffset _waitSaidUntil;

    private bool _carriesOn;
    private DateTimeOffset _declinedUntil;
    private Task<bool>? _askingUser;

    // How often a press may ask during a pause.
    private static readonly TimeSpan LetThroughEvery = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan LetThroughEveryWhenRefused = TimeSpan.FromHours(1);

    // How long a No to carrying on stands for the other requests of the same press.
    private static readonly TimeSpan DeclinedFor = TimeSpan.FromSeconds(30);

    public SpModTraffic(TimeProvider? clock = null, SpModUsage? usage = null)
    {
        _clock = clock ?? TimeProvider.System;
        Usage = usage ?? new SpModUsage(clock: _clock);
        Requests = new SpModRequestCount(_clock);
        _pace = new SpModPace(_clock, Usage.OthersLastMinute);

        if (Usage.RefusedUntil is not { } until) return;
        _pausedUntil = until;
        _pausedFor = SpModHold.Refused;
    }

    private sealed class Pass
    {
        private int _used;

        public bool Use() => Interlocked.Exchange(ref _used, 1) == 0;
    }

    internal TimeProvider Clock => _clock;

    public SpModRequestCount Requests { get; }

    public SpModUsage Usage { get; }

    // The requests this copy of the app sent in the last 60 seconds.
    public int SentThisMinute => _pace.Count;

    // With those of every other copy known of on the connection, which SpModMinute goes by.
    public int CountedThisMinute => _pace.Count + Usage.OthersLastMinute().Sum(o => o.Count);

    // Asks the user whether to go on sending from SpModBudget.AsksFrom, given the count. Without it they are sent.
    public Func<int, Task<bool>>? AskToCarryOn { get; set; }

    // When sp-mod takes requests again, or null when it isn't pausing them.
    public DateTimeOffset? PausedUntil
    {
        get
        {
            lock (_lock) return _pausedUntil > _clock.GetUtcNow() ? _pausedUntil : null;
        }
    }

    // What holds back a request the user makes, and until when; null when nothing does.
    public (SpModHold Why, DateTimeOffset Until)? Held
    {
        get
        {
            lock (_lock)
                if (_pausedUntil > _clock.GetUtcNow()) return (_pausedFor, _pausedUntil);

            return Usage.Total >= SpModBudget.Stops ? (SpModHold.DayLimit, Usage.DropsBelow(SpModBudget.Stops)) : null;
        }
    }

    // Marks what it asks as a background lookup, which nothing waits for. Automatic too.
    public static async Task<T> BackgroundAsync<T>(Func<Task<T>> ask)
    {
        InBackground.Value = true;
        Automatic.Value = true;
        return await ask().ConfigureAwait(false);
    }

    // Marks what it asks as nobody's press: the first to stop when a day's requests run high.
    public static async Task<T> AutomaticAsync<T>(Func<Task<T>> ask)
    {
        Automatic.Value = true;
        return await ask();
    }

    public static async Task AutomaticAsync(Func<Task> ask)
    {
        Automatic.Value = true;
        await ask();
    }

    public static bool IsAutomatic => Automatic.Value;

    //
    // For a button that asks sp-mod: the first request of it goes out even during a pause, as the
    // connection may have changed since - once a minute at most. An answer ends the pause; a refusal
    // leaves the rest unsent.
    //
    public static async Task<T> AskAnywayAsync<T>(Func<Task<T>> ask)
    {
        var pass = new Pass();
        Press.Value = pass;
        Automatic.Value = false;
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

    internal async Task<T> TrackAsync<T>(Func<Task<T>> ask, CancellationToken ct = default)
    {
        DateTimeOffset? pause;
        var letThrough = false;

        // Everything is looked at again after a wait: sp-mod can have asked for a pause in the meantime.
        while (true)
        {
            StopWhenOff();

            SpModHold pausedFor;
            lock (_lock)
            {
                pause = _pausedUntil > _clock.GetUtcNow() ? _pausedUntil : null;
                pausedFor = _pausedFor;
            }

            if (pause is { } until && !letThrough && !(letThrough = LetsThrough(pausedFor)))
                throw NotSent(pausedFor, until);

            await KeepToTheDaysLimitsAsync().ConfigureAwait(false);

            if (_pace.Take(Automatic.Value ? SpModMinute.AutomaticWaits : SpModMinute.Waits) is not { } wait) break;

            SayWaiting(wait);
            await Task.Delay(wait, _clock, ct).ConfigureAwait(false);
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
            Pause(ex.Why, next, evenIfShorter: pause is not null);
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

    // Looked at before a request takes its place, and by SpModApiClient again right before it is sent.
    internal void StopWhenOff()
    {
        if (!Usage.IsOff) return;

        throw new SpModApiRateLimitedException(null, "requests are switched off", null)
        {
            Why = SpModHold.SwitchedOff,
            NotSent = true,
        };
    }

    // Counts a request sent as part of another, which doesn't wait for its place.
    internal void SentWithoutWaiting() => _pace.Add();

    // Once for all the requests of the same wait.
    private void SayWaiting(TimeSpan wait)
    {
        if (wait < TimeSpan.FromSeconds(1)) return;

        lock (_lock)
        {
            var now = _clock.GetUtcNow();
            if (now < _waitSaidUntil && _waitSaidUntil - now <= TimeSpan.FromMinutes(1)) return;
            _waitSaidUntil = now + wait;
        }

        AppLog.Info("Http", $"many requests to sp-mod in the last minute, so the next {(Automatic.Value ? "automatic one" : "one")} waits {wait.TotalSeconds:F0}s");
    }

    private void Pause(SpModHold why, DateTimeOffset until, bool evenIfShorter)
    {
        lock (_lock)
        {
            if (!evenIfShorter && until <= _pausedUntil) return;
            _pausedUntil = until;
            _pausedFor = why;
        }

        Usage.RefusedUntil = why == SpModHold.Refused ? until : null;
    }

    private SpModApiRateLimitedException NotSent(SpModHold why, DateTimeOffset until)
    {
        var left = Math.Max(1, Math.Ceiling((until - _clock.GetUtcNow()).TotalSeconds));
        return new SpModApiRateLimitedException(null, $"{why}, {until.ToLocalTime():HH:mm:ss}", TimeSpan.FromSeconds(left))
        {
            Why = why,
            Until = until,
            NotSent = true,
        };
    }

    private async Task KeepToTheDaysLimitsAsync()
    {
        var sent = Usage.Total;
        if (sent < SpModBudget.AsksFrom)
            lock (_lock) _carriesOn = false;

        if (sent < SpModBudget.AutomaticStops) return;

        SpModApiRateLimitedException Over(SpModHold why, int limit) => NotSent(why, Usage.DropsBelow(limit));

        if (Automatic.Value) throw Over(SpModHold.AutomaticLimit, SpModBudget.AutomaticStops);
        if (sent >= SpModBudget.Stops) throw Over(SpModHold.DayLimit, SpModBudget.Stops);
        if (sent < SpModBudget.AsksFrom || AskToCarryOn is not { } ask) return;
        if (!await CarriesOnAsync(ask, sent).ConfigureAwait(false)) throw Over(SpModHold.NotCarriedOn, SpModBudget.AsksFrom);
    }

    // One question for all the requests waiting on it.
    private async Task<bool> CarriesOnAsync(Func<int, Task<bool>> ask, int sent)
    {
        Task<bool> answer;
        lock (_lock)
        {
            if (_carriesOn) return true;
            if (_clock.GetUtcNow() < _declinedUntil) return false;
            answer = _askingUser ??= ask(sent);
        }

        var yes = false;
        try
        {
            yes = await answer.ConfigureAwait(false);
        }
        finally
        {
            lock (_lock)
            {
                if (_askingUser == answer)
                {
                    _askingUser = null;
                    _carriesOn = yes;
                    if (!yes) _declinedUntil = _clock.GetUtcNow() + DeclinedFor;
                }
            }
        }

        return yes;
    }

    private bool LetsThrough(SpModHold pausedFor)
    {
        if (Press.Value is not { } pass) return false;

        lock (_lock)
        {
            var now = _clock.GetUtcNow();
            var every = pausedFor == SpModHold.Refused ? LetThroughEveryWhenRefused : LetThroughEvery;
            if (now - _lastLetThrough < every || !pass.Use()) return false;
            _lastLetThrough = now;
            return true;
        }
    }

    private void EndPause(DateTimeOffset pause)
    {
        lock (_lock)
        {
            if (_pausedUntil != pause) return;
            _pausedUntil = default;
        }

        Usage.RefusedUntil = null;
    }
}
