using TCFModManager.Core.Services;

namespace TCFModManager.Core.SpModApi;

// The limit on the requests of a minute to sp-mod's website (OPEN-107 Q15). Past 10, sp-mod puts a check that only
// a browser can pass in front of the connection.
public static class SpModWebMinute
{
    // Downloads wait here.
    public const int Waits = 8;
}

// The requests to sp-mod's website in the last 60 seconds that the app knows of: the start of each download, as its
// link is one of the site's, and the pages opened from the app.
public sealed class SpModWebPace(TimeProvider? clock = null)
{
    private readonly SpModPace _pace = new(clock ?? TimeProvider.System, () => []);

    internal TimeProvider Clock { get; } = clock ?? TimeProvider.System;

    // Takes a place for a download and returns null, or how long until one is free.
    internal TimeSpan? Take() => _pace.Take(SpModWebMinute.Waits);

    // Counts a page that was opened, when it is one of sp-mod's.
    public void Opened(string? address)
    {
        if (Uri.TryCreate(address, UriKind.Absolute, out var uri) && DownloadHttpException.IsSpModHost(uri.Host)) _pace.Add();
    }
}
