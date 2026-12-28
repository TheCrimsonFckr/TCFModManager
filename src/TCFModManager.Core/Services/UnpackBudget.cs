namespace TCFModManager.Core.Services;

// How much an archive may unpack to: 100 times its own size, and never less than 2 GB. A small archive
// made to fill the drive is stopped there; the biggest real mods unpack to a few times their size.
internal sealed class UnpackBudget(long max)
{
    public const long Least = 2L * 1024 * 1024 * 1024;

    public const int MostTimesArchive = 100;

    // What a file costs on disk however small it is, so an archive of nothing but empty files ends too.
    public const long PerFile = 4096;

    private long _used;

    public static long For(long archiveBytes) =>
        archiveBytes > long.MaxValue / MostTimesArchive ? long.MaxValue : Math.Max(Least, archiveBytes * MostTimesArchive);

    // Before a file is written: its own cost, and the size the archive gives for it.
    public void Begin(long declared)
    {
        Add(PerFile);
        if (declared > max - _used) throw TooLarge();
    }

    // As bytes are about to be written, or once they have been.
    public void Add(long bytes)
    {
        if (bytes > max - _used) throw TooLarge();
        _used += bytes;
    }

    private ModInstallException TooLarge() => new(ModInstallFailure.UnpacksTooLarge) { ExpectedBytes = max };
}
