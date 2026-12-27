using System.Security.Cryptography;
using System.Text;
using TCFModManager.Core.Services;

namespace TCFModManager.Core.ServerMap.Hosting;

// The key the players send. Read again whenever its file changes; made when there is none. A key file
// that can't be read is left alone: Current is "" until it can be, and Verify accepts nothing for "".
public static class HostKey
{
    public const string HeaderName = ServerMapEndpoint.KeyHeaderName;

    public const string FileName = ServerMapKeyFile.FileName;

    private const string Alphabet = "23456789ABCDEFGHJKMNPQRSTVWXYZ";

    private const int KeyLength = 24;

    private const int GroupSize = 4;

    private static readonly object Gate = new();

    private static string? _key;

    private static bool _saidUnreadable;

    private static string? _keyPath;
    private static string? _cachedPath;
    private static long _cachedLength;
    private static DateTime _cachedWrittenUtc;

    public static string Current(string configDirectory)
    {
        var path = Path.Combine(configDirectory, FileName);

        var unreadable = false;
        FileInfo? info = null;
        try
        {
            var candidate = new FileInfo(path);
            if (candidate.Exists) info = candidate;
        }
        catch (IOException)
        {
        }

        lock (Gate)
        {
            if (_key is not null
                && info is not null
                && _cachedPath == path
                && _cachedLength == info.Length
                && _cachedWrittenUtc == info.LastWriteTimeUtc)
            {
                return _key;
            }

            var existing = info is null ? null : Read(path, out unreadable);
            if (info is not null && existing is not null)
            {
                _cachedPath = path;
                _cachedLength = info.Length;
                _cachedWrittenUtc = info.LastWriteTimeUtc;
                _keyPath = path;
                return _key = existing;
            }

            if (_key is not null && _keyPath == path) return _key;

            if (unreadable) return "";

            return Write(configDirectory, Generate());
        }
    }

    private static string Write(string configDirectory, string key)
    {
        var path = Path.Combine(configDirectory, FileName);

        try
        {
            Directory.CreateDirectory(configDirectory);
            File.WriteAllText(path, key + Environment.NewLine, new UTF8Encoding(false));

            var written = new FileInfo(path);
            _cachedPath = path;
            _cachedLength = written.Length;
            _cachedWrittenUtc = written.LastWriteTimeUtc;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _cachedPath = null;
        }

        _keyPath = path;
        return _key = key;
    }

    public static bool Verify(string expected, string? presented)
    {
        if (string.IsNullOrWhiteSpace(presented)) return false;

        var key = Normalize(expected);
        if (key.Length == 0) return false;

        var a = Encoding.UTF8.GetBytes(key);
        var b = Encoding.UTF8.GetBytes(Normalize(presented));

        return CryptographicOperations.FixedTimeEquals(a, b);
    }

    public static string Normalize(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return "";

        var builder = new StringBuilder(KeyLength);

        foreach (var c in key)
        {
            if (char.IsLetterOrDigit(c)) builder.Append(char.ToUpperInvariant(c));
        }

        return builder.ToString();
    }

    private static string Generate()
    {
        var builder = new StringBuilder(KeyLength + KeyLength / GroupSize);

        for (var i = 0; i < KeyLength; i++)
        {
            if (i > 0 && i % GroupSize == 0) builder.Append('-');

            builder.Append(Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)]);
        }

        return builder.ToString();
    }

    private static string? Read(string path, out bool unreadable)
    {
        unreadable = false;
        try
        {
            if (!File.Exists(path)) return null;

            var contents = File.ReadAllText(path);
            _saidUnreadable = false;

            return string.IsNullOrWhiteSpace(Normalize(contents)) ? null : contents.Trim();
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!_saidUnreadable) AppLog.Warn("ServerMap", $"couldn't read the key in {path}: {ex.Message}");
            _saidUnreadable = unreadable = true;
            return null;
        }
    }
}
