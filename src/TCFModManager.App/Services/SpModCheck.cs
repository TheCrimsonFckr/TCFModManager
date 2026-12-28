namespace TCFModManager.App.Services;

// How a background question to sp-mod went. Wait is set when sp-mod was rate limiting.
public readonly record struct SpModCheck(bool Failed, TimeSpan? Wait)
{
    public static SpModCheck Answered => default;
}
