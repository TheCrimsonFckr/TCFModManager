using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using TCFModManager.Core.Services;

namespace TCFModManager.Core.ServerMap.Hosting;

// The host's switches in servermap.json (see ServerMapServerSettings). A file that can't be read means the last
// good read, or every switch on when there wasn't one.
public sealed record HostSettings
{
    public const string FileName = "servermap.json";

    public static readonly HostSettings Defaults = new();

    private static readonly HostSettings AllOn = new() { LanOnly = true, HideOtherProfiles = true, ProtectOtherProfiles = true };

    public bool LanOnly { get; init; }

    public bool HideOtherProfiles { get; init; }

    public bool ProtectOtherProfiles { get; init; }

    private static readonly object Gate = new();
    private static string? _cachedPath;
    private static long _cachedLength = -1;
    private static DateTime _cachedWrittenUtc;
    private static HostSettings _cached = Defaults;
    private static string? _warned;

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    public static HostSettings Current(string configDirectory)
    {
        var path = Path.Combine(configDirectory, FileName);

        lock (Gate)
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists) return Remember(path, -1, default, Defaults);

                if (path == _cachedPath && info.Length == _cachedLength && info.LastWriteTimeUtc == _cachedWrittenUtc)
                    return _cached;

                var read = JsonSerializer.Deserialize<HostSettings>(File.ReadAllText(path), Json)
                    ?? throw new JsonException("it holds no settings");
                return Remember(path, info.Length, info.LastWriteTimeUtc, read);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                var settings = path == _cachedPath && _cachedLength >= 0 ? _cached : AllOn;
                WarnOnce(path, ex, settings);
                return settings;
            }
        }
    }

    private static void WarnOnce(string path, Exception ex, HostSettings settings)
    {
        var problem = $"{path}|{ex.Message}";
        if (problem == _warned) return;

        _warned = problem;
        AppLog.Warn("ServerMap", $"couldn't read {path}: {ex.Message}; {(settings == AllOn ? "every switch counts as on" : "going by the last good read")}");
    }

    private static HostSettings Remember(string path, long length, DateTime written, HostSettings settings)
    {
        _cachedPath = path;
        _cachedLength = length;
        _cachedWrittenUtc = written;
        _cached = settings;
        _warned = null;
        return settings;
    }
}

// This PC, the private ranges, link-local, and 100.64.0.0/10, which is what Tailscale gives its machines.
public static class LocalNetwork
{
    public static bool IsLocal(string? address) =>
        IPAddress.TryParse(address, out var parsed) && IsLocal(parsed);

    public static bool IsLocal(IPAddress? address)
    {
        if (address is null) return false;
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();

        if (IPAddress.IsLoopback(address)) return true;

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            return b[0] == 10
                || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 169 && b[1] == 254)
                || (b[0] == 100 && b[1] >= 64 && b[1] <= 127);
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var b = address.GetAddressBytes();
            return (b[0] & 0xFE) == 0xFC           // fc00::/7 unique local
                || (b[0] == 0xFE && (b[1] & 0xC0) == 0x80); // fe80::/10 link-local
        }

        return false;
    }
}
