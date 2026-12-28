namespace TCFModManager.Core.Services;

public enum DownloadBreak
{
    // Nothing arrived for Idle.
    Stalled,

    // The server sent part of the file when all of it was asked for.
    OnlyPartSent,
}

// A download that stopped part way with no error from the network itself. Worded by the app's DownloadProblems.
public sealed class DownloadBrokenException(DownloadBreak kind, string logText, TimeSpan? idle = null)
    : HttpIOException(HttpRequestError.ResponseEnded, logText)
{
    public DownloadBreak Kind { get; } = kind;

    public TimeSpan? Idle { get; } = idle;
}
