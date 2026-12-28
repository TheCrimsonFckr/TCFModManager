namespace TCFModManager.Core.Services;

// One data file that couldn't be read. BackupFrom is when the backup now in its place was taken, null
// when there was no good one. Copy is where the damaged file was kept, null when it couldn't be copied.
public sealed record DamagedFile(string Path, DateTime? BackupFrom, string? Copy)
{
    public bool Restored => BackupFrom is not null;
}

//
// OPEN-103 S6 (R2): puts the newest good backup in the place of a data file that can't be read, and
// holds what happened until the window asks for it.
//
public static class DamagedFiles
{
    // True when the file at path could be understood; value is what it held, which can be null. Lets an IOException through.
    public delegate bool Reader<T>(string path, out T? value) where T : class;

    private static readonly Lock RecoverGate = new();
    private static readonly Lock WaitingGate = new();
    private static readonly List<DamagedFile> Waiting = [];
    private static readonly HashSet<(string Path, string? Copy)> Told = [];

    // Raised on whichever thread read the file.
    public static event Action? Found;

    public static IReadOnlyList<DamagedFile> Take()
    {
        lock (WaitingGate)
        {
            DamagedFile[] taken = [.. Waiting];
            Waiting.Clear();
            return taken;
        }
    }

    public static T? Recover<T>(string path, Reader<T> read) where T : class
    {
        T? value;
        var putBack = false;

        lock (RecoverGate)
        {
            if (!File.Exists(path)) return null;
            if (read(path, out var now)) return now;

            var name = Path.GetFileName(path);
            var copy = SafeFile.PreserveDamaged(path);

            value = NewestGood(path, read, out var backup, out var taken);
            if (value is null)
            {
                AppLog.Error("Data", $"{name}: no good backup to load, carried on without it");
            }
            else
            {
                putBack = copy is not null && TryPutBack(path, backup!);
                AppLog.Warn("Data", $"{name}: loaded the backup {Path.GetFileName(backup)}{(putBack ? "" : ", but couldn't put it in the file's place")}");
            }

            var found = new DamagedFile(Path.GetFullPath(path), taken, copy);

            lock (WaitingGate)
            {
                var told = putBack ? Told.Remove((found.Path, found.Copy)) : !Told.Add((found.Path, found.Copy));
                if (told) return value;
                Waiting.Add(found);
            }
        }

        Found?.Invoke();
        return value;
    }

    private static T? NewestGood<T>(string path, Reader<T> read, out string? backup, out DateTime? taken) where T : class
    {
        foreach (var (file, when) in SafeFile.BackupsOf(path))
        {
            try
            {
                if (!read(file, out var value) || value is null) continue;

                backup = file;
                taken = when;
                return value;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("Data", $"couldn't read the backup {Path.GetFileName(file)} of {Path.GetFileName(path)}: {ex.Message}");
            }
        }

        backup = null;
        taken = null;
        return null;
    }

    private static bool TryPutBack(string path, string backup)
    {
        try
        {
            SafeFile.WriteBytes(path, File.ReadAllBytes(backup));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("Data", $"couldn't write {Path.GetFileName(path)}: {ex.Message}");
            return false;
        }
    }
}
