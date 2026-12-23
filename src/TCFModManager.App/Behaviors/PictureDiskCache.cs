using System.IO;
using System.Security.Cryptography;
using System.Text;
using TCFModManager.Core.Services;

namespace TCFModManager.App.Behaviors;

//
// OPEN-88 O7: the pictures the app fetched, kept in data\pictureCache as the files that came down,
// one per URL, so a picture seen before comes from disk rather than the network - after a restart, or
// after the in-memory caches let go. Up to 200 MB; the oldest-used go first, trimmed at start.
//
internal static class PictureDiskCache
{
    private const long Budget = 200L * 1024 * 1024;

    private static string Folder => Path.Combine(AppPaths.DataDirectory, "pictureCache");

    private static string OldFolder => Path.Combine(AppPaths.DataDirectory, "imageCache");

    public static async Task<byte[]> GetAsync(string url, Func<Task<byte[]>> fetch)
    {
        var file = FileFor(url);

        try
        {
            if (File.Exists(file) && await File.ReadAllBytesAsync(file) is { Length: > 0 } kept)
            {
                File.SetLastWriteTimeUtc(file, DateTime.UtcNow);
                return kept;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Debug("Pictures", $"couldn't read the kept copy of {url}: {ex.Message}");
        }

        var bytes = await fetch();
        Store(file, bytes);
        return bytes;
    }

    // A kept copy that wouldn't decode is not handed out again.
    public static void Forget(string url)
    {
        try
        {
            File.Delete(FileFor(url));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Debug("Pictures", $"couldn't forget the kept copy of {url}: {ex.Message}");
        }
    }

    public static void TrimAtStart() => _ = Task.Run(() =>
    {
        ClearOld();
        Trim();
    });

    private static void ClearOld()
    {
        try
        {
            if (!Directory.Exists(OldFolder)) return;

            Directory.Delete(OldFolder, recursive: true);
            AppLog.Info("Pictures", "cleared the old image cache");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Debug("Pictures", $"couldn't clear the old image cache: {ex.Message}");
        }
    }

    private static void Store(string file, byte[] bytes)
    {
        if (bytes.Length == 0) return;

        var temp = $"{file}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Debug("Pictures", $"couldn't keep a picture: {ex.Message}");
            try
            {
                File.Delete(temp);
            }
            catch (Exception left) when (left is IOException or UnauthorizedAccessException)
            {
                AppLog.Debug("Pictures", $"left {Path.GetFileName(temp)} behind: {left.Message}");
            }
        }
    }

    private static void Trim()
    {
        try
        {
            if (!Directory.Exists(Folder)) return;

            var files = new DirectoryInfo(Folder).EnumerateFiles().ToList();
            foreach (var temp in files.Where(f => f.Name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))) temp.Delete();

            var kept = files.Where(f => !f.Name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ToList();

            long held = 0;
            var dropped = 0;
            foreach (var file in kept)
            {
                held += file.Length;
                if (held <= Budget) continue;

                file.Delete();
                dropped++;
            }

            AppLog.Debug("Pictures", $"image cache: {kept.Count - dropped} kept, {dropped} dropped, {Math.Min(held, Budget) / 1048576}MB");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Debug("Pictures", $"couldn't trim the image cache: {ex.Message}");
        }
    }

    private static string FileFor(string url) =>
        Path.Combine(Folder, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url))));
}
