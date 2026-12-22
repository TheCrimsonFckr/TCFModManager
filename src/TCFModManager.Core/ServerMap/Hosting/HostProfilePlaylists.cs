using System.Text.Json;

namespace TCFModManager.Core.ServerMap.Hosting;

public sealed class HostProfilePlaylists
{
    public const string FileName = ServerMapProfilePlaylists.FileName;

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    private readonly object _gate = new();
    private readonly string _path;
    private IReadOnlyDictionary<string, string> _playlists = new Dictionary<string, string>();
    private long _length = -1;
    private DateTime _written;

    public HostProfilePlaylists(string configDirectory) => _path = Path.Combine(configDirectory, FileName);

    public IReadOnlyDictionary<string, string> Current()
    {
        lock (_gate)
        {
            try
            {
                var info = new FileInfo(_path);
                if (!info.Exists)
                {
                    _length = -1;
                    return _playlists = new Dictionary<string, string>();
                }

                if (info.Length == _length && info.LastWriteTimeUtc == _written) return _playlists;

                var stored = JsonSerializer.Deserialize<StoredPlaylists>(File.ReadAllText(_path), Json);
                _playlists = (stored?.Playlists ?? [])
                    .Where(p => HostProfiles.IsProfileId(p.Key) && !string.IsNullOrWhiteSpace(p.Value))
                    .ToDictionary(p => p.Key, p => p.Value!);
                _length = info.Length;
                _written = info.LastWriteTimeUtc;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
            }

            return _playlists;
        }
    }

    private sealed class StoredPlaylists
    {
        public Dictionary<string, string?>? Playlists { get; set; }
    }
}
