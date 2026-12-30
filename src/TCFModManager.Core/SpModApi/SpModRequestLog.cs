using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using TCFModManager.Core.Services;

namespace TCFModManager.Core.SpModApi;

//
// The log line for one request to sp-mod: its address, the answer and how long it took. Debug, apart
// from a 429 or 403 from the API, which is always written and says how many requests went out before it.
//
// Never in it: request headers, a reply's body or cookies, the query of a download, a hidden list's
// share token.
//
internal sealed class SpModRequestLog
{
    internal const string Area = "Http";
    internal const int MaxQueryLength = 300;

    private readonly Func<string> _address;
    private readonly string? _host;
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private SpModRequestLog(Func<string> address, string? host = null)
    {
        _address = address;
        _host = host;
    }

    private static bool DebugIsOn => AppLog.MinimumLevel <= LogLevel.Debug;

    // url is the path and query, as SpModApiClient builds it.
    public static SpModRequestLog Api(string url) => new(() => ApiAddress(url));

    public static SpModRequestLog Download(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
            ? new(() => DownloadHttpException.IsSpModHost(uri.Host) ? uri.AbsolutePath : uri.GetLeftPart(UriPartial.Path), uri.Host)
            : new(() => "an address that can't be read");

    public static SpModRequestLog List(Uri url) =>
        new(() => new Uri(SpModListImport.WithoutShareToken(url)).AbsolutePath);

    // The whole reply is in. With sent, a 429 or 403 is written whatever the level.
    public void Answered(HttpResponseMessage response, SpModRequestCount? sent = null)
    {
        var limited = sent is not null && response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.Forbidden;
        if (!limited && !DebugIsOn) return;

        var line = $"{(int)response.StatusCode} in {Elapsed} ms";

        if (limited && response.StatusCode == HttpStatusCode.TooManyRequests) line += $", Retry-After {RetryAfter(response.Headers)}";
        else if (response.Content.Headers.ContentLength is { } bytes) line += $", {Size(bytes)}";

        line += Cache(response.Headers);
        if (!response.IsSuccessStatusCode) line += $", ray {First(response.Headers, "CF-RAY") ?? "none"}";
        if (First(response.Headers, "cf-mitigated") is { } mitigated) line += $", cf-mitigated {mitigated}";
        if (limited) line += $", {Counts(sent!.Recent())}";

        AppLog.Write(limited ? LogLevel.Warn : LogLevel.Debug, Area, Line(line));
    }

    // The headers of a download are in; the file comes after.
    public void HeadersCame(HttpResponseMessage response)
    {
        if (!DebugIsOn) return;

        var host = response.RequestMessage?.RequestUri?.Host;
        var line = $"{(int)response.StatusCode}, headers in {Elapsed} ms";

        if (host is not null && !host.Equals(_host, StringComparison.OrdinalIgnoreCase)) line += $" from {host}";
        else if (DownloadHttpException.IsSpModHost(host)) line += Cache(response.Headers);

        AppLog.Debug(Area, Line(line));
    }

    public void Failed(Exception ex)
    {
        if (!DebugIsOn) return;

        AppLog.Debug(Area, Line(ex switch
        {
            OperationCanceledException { InnerException: TimeoutException } => $"no reply after {Elapsed} ms, timed out",
            OperationCanceledException => $"cancelled after {Elapsed} ms",
            HttpRequestException http => $"no reply after {Elapsed} ms, {http.HttpRequestError}: {http.Message}",
            _ => $"no reply after {Elapsed} ms, {ex.GetType().Name}: {ex.Message}",
        }));
    }

    public void NotSent(DateTimeOffset? until, SpModHold why, int sentInADay)
    {
        if (!DebugIsOn) return;

        var end = until is { } at ? $" until {Clock(at, "HH:mm:ss")}" : "";
        AppLog.Debug(Area, Line(why switch
        {
            SpModHold.RateLimit => $"not sent, paused{end}",
            SpModHold.Refused => $"not sent, connection refused{end}",
            SpModHold.SwitchedOff => "not sent, requests are switched off",
            _ => $"not sent, {why}{end}, {sentInADay} in 24 hours",
        }));
    }

    public static void Write(SpModRequestSummary? summary)
    {
        if (summary is null) return;

        AppLog.Info(Area, string.Create(CultureInfo.InvariantCulture,
            $"{summary.Total} API request(s) to sp-mod from {Clock(summary.First, "HH:mm")} to {Clock(summary.Last, "HH:mm")}, "
            + $"{summary.BusiestMinute} in the busiest minute, lowest x-ratelimit-remaining {summary.LowestRemaining?.ToString(CultureInfo.InvariantCulture) ?? "none"}"));
    }

    // x-ratelimit-remaining, from a reply sp-mod made for this request and not one of Cloudflare's saved copies.
    public static int? RemainingIn(HttpResponseMessage response) =>
        !string.Equals(First(response.Headers, "cf-cache-status"), "HIT", StringComparison.OrdinalIgnoreCase)
        && int.TryParse(First(response.Headers, "x-ratelimit-remaining"), NumberStyles.None, CultureInfo.InvariantCulture, out var left)
            ? left
            : null;

    private long Elapsed => _clock.ElapsedMilliseconds;

    private string Line(string outcome) => $"GET {_address()} -> {outcome}";

    private static string ApiAddress(string url)
    {
        var mark = url.IndexOf('?');
        if (mark < 0) return url;

        var query = new string([.. Uri.UnescapeDataString(url[(mark + 1)..]).Select(c => char.IsControl(c) ? ' ' : c)]);
        if (query.Length > MaxQueryLength) query = query[..MaxQueryLength] + "...";
        return $"{url[..mark]}?{query}";
    }

    private static string Size(long bytes) =>
        string.Create(CultureInfo.InvariantCulture, $"{(bytes + 1023) / 1024} KB");

    private static string Cache(HttpResponseHeaders headers) =>
        $", cache {First(headers, "cf-cache-status") ?? "none"}, age {(First(headers, "Age") is { } age ? $"{age} s" : "none")}";

    private static string RetryAfter(HttpResponseHeaders headers) => headers.RetryAfter switch
    {
        { Delta: { } wait } => string.Create(CultureInfo.InvariantCulture, $"{wait.TotalSeconds:0} s"),
        { Date: { } date } => date.ToString("R", CultureInfo.InvariantCulture),
        _ => "none",
    };

    internal static string Counts(SpModRecentRequests recent) =>
        $"sent {recent.InTenSeconds} in 10 s, {recent.InSixtySeconds} in 60 s"
        + (recent.ByEndpoint.Count == 0 ? "" : $" ({string.Join(", ", recent.ByEndpoint.Select(e => $"{e.Key} {e.Value}"))})");

    private static string Clock(DateTimeOffset time, string format) =>
        time.ToLocalTime().ToString(format, CultureInfo.InvariantCulture);

    private static string? First(HttpResponseHeaders headers, string name) =>
        headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;
}
