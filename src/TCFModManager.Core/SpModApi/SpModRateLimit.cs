using System.Net.Http.Headers;
using TCFModManager.Core.Services;

namespace TCFModManager.Core.SpModApi;

//
// Waits out a short 429 and asks again. sp-mod allows 300 requests a minute per address, shared with
// everything else the app does. Cloudflare, in front of it, blocks a connection for an hour after a
// burst (OPEN-102): a wait that long is not waited out, and the caller says when it ends.
//
public static class SpModRateLimit
{
    public const int MaxRetries = 3;

    // The longest Retry-After that is waited out.
    private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(90);

    // When sp-mod doesn't say how long.
    private static readonly TimeSpan DefaultWait = TimeSpan.FromSeconds(20);

    private static readonly TimeSpan MaxPause = TimeSpan.FromDays(1);

    // How long nothing is sent after a 429.
    internal static TimeSpan PauseFor(TimeSpan? retryAfter) =>
        retryAfter is { } after && after > TimeSpan.Zero ? (after < MaxPause ? after : MaxPause) : DefaultWait;

    // How long to wait before asking again, or null when that is too long to wait out.
    public static TimeSpan? WaitFor(SpModApiRateLimitedException ex)
    {
        var pause = PauseFor(ex.RetryAfter);
        return pause <= MaxWait ? pause : null;
    }

    public static async Task<T> RetryingAsync<T>(
        Func<Task<T>> call, string source, CancellationToken ct, IProgress<TimeSpan>? waiting = null, TimeProvider? clock = null)
    {
        for (var attempt = 0; ; attempt++)
        {
            TimeSpan wait;
            try
            {
                return await call().ConfigureAwait(false);
            }
            catch (SpModApiRateLimitedException ex) when (attempt < MaxRetries && WaitFor(ex) is not null)
            {
                wait = WaitFor(ex)!.Value;
            }

            AppLog.Warn(source, $"rate limited by sp-mod, waiting {wait.TotalSeconds:0}s");
            waiting?.Report(wait);
            await Task.Delay(wait, clock ?? TimeProvider.System, ct).ConfigureAwait(false);
        }
    }

    internal static string LogLine(string path, HttpResponseMessage response)
    {
        var headers = response.Headers;
        return $"429 for {path}: Retry-After {headers.RetryAfter?.ToString() ?? "none"}, "
            + $"cf-cache-status {First(headers, "cf-cache-status")}, Age {First(headers, "Age")}, CF-RAY {First(headers, "CF-RAY")}";
    }

    private static string First(HttpResponseHeaders headers, string name) =>
        headers.TryGetValues(name, out var values) ? values.First() : "none";
}
