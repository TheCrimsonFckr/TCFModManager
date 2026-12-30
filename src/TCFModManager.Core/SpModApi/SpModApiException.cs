using System.Net;

namespace TCFModManager.Core.SpModApi;

// Thrown for any non-2xx response from the sp-mod.com API.
public class SpModApiException : Exception
{
    public HttpStatusCode StatusCode { get; }

    // The API's machine-readable error code (e.g. "VALIDATION_FAILED", "NOT_FOUND"), if any.
    public string? Code { get; }

    public SpModApiException(HttpStatusCode statusCode, string? code, string message)
        : base(message)
    {
        StatusCode = statusCode;
        Code = code;
    }
}

// Why a request to sp-mod got no answer that a later one would get.
public enum SpModHold
{
    // sp-mod's 429: too many requests at once.
    RateLimit,

    // sp-mod refuses everything from this connection (403).
    Refused,

    // The app's own limits on the requests of a day, see SpModBudget: an automatic request, one the
    // user chose not to send, and any at all.
    AutomaticLimit,
    NotCarriedOn,
    DayLimit,

    // Requests are switched off, see SpModUsage.IsOff. It has no end, so Until is null.
    SwitchedOff,
}

// Thrown when sp-mod, or the app's own limit, holds requests back. Callers should back off for RetryAfter before retrying.
public sealed class SpModApiRateLimitedException : SpModApiException
{
    public TimeSpan? RetryAfter { get; }

    public SpModHold Why { get; init; } = SpModHold.RateLimit;

    // When sp-mod takes requests again.
    public DateTimeOffset? Until { get; init; }

    // Not a reply from sp-mod: the app kept to a pause it was already asked for.
    public bool NotSent { get; init; }

    public SpModApiRateLimitedException(string? code, string message, TimeSpan? retryAfter)
        : base(HttpStatusCode.TooManyRequests, code, message)
    {
        RetryAfter = retryAfter;
    }
}
