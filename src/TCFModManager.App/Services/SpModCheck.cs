using TCFModManager.Core.SpModApi;

namespace TCFModManager.App.Services;

// How a background question to sp-mod went. Wait is how long until it can be asked again, when sp-mod
// was rate limiting; PausedUntil is set too when that is longer than the app waits out in silence.
public readonly record struct SpModCheck(bool Failed, TimeSpan? Wait, DateTimeOffset? PausedUntil = null)
{
    public static SpModCheck Answered => default;

    public static SpModCheck FailedWith(Exception ex) => ex switch
    {
        SpModApiRateLimitedException limited when SpModRateLimit.WaitFor(limited) is { } wait => new(true, wait),
        SpModApiRateLimitedException { Until: { } until } => new(true, Left(until), until),
        _ => new(true, null),
    };

    private static TimeSpan Left(DateTimeOffset until)
    {
        var left = until - DateTimeOffset.UtcNow;
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }
}
