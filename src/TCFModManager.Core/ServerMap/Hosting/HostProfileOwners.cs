using System.Text.Json;

namespace TCFModManager.Core.ServerMap.Hosting;

// Which machine made which profile, in profile-owners.json. The host can hand one over (see ServerMapProfileOwners).
public sealed class HostProfileOwners
{
    public const string FileName = "profile-owners.json";

    public static readonly TimeSpan ClaimWindow = TimeSpan.FromMinutes(10);

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private readonly object _gate = new();
    private readonly string _path;
    private Dictionary<string, string> _owners = new(StringComparer.OrdinalIgnoreCase);
    private long _length = -1;
    private DateTime _written;

    public HostProfileOwners(string configDirectory) => _path = Path.Combine(configDirectory, FileName);

    public IReadOnlyList<string> OwnedBy(string? clientId)
    {
        if (!ClientReport.IsClientId(clientId)) return [];

        lock (_gate)
        {
            Refresh();
            return _owners.Where(o => string.Equals(o.Value, clientId, StringComparison.OrdinalIgnoreCase))
                .Select(o => o.Key)
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    public bool IsOwner(string profileId, string? clientId)
    {
        if (!ClientReport.IsClientId(clientId)) return false;

        lock (_gate)
        {
            Refresh();
            return _owners.TryGetValue(profileId, out var owner) && string.Equals(owner, clientId, StringComparison.OrdinalIgnoreCase);
        }
    }

    public ClaimOutcome Claim(string profileId, string clientId, DateTime? profileCreatedUtc, DateTimeOffset now)
    {
        lock (_gate)
        {
            Refresh();

            if (_owners.TryGetValue(profileId, out var owner))
            {
                return string.Equals(owner, clientId, StringComparison.OrdinalIgnoreCase)
                    ? ClaimOutcome.Claimed
                    : ClaimOutcome.OwnedByAnother;
            }

            if (profileCreatedUtc is not { } created) return ClaimOutcome.NoSuchProfile;
            if (now.UtcDateTime - created > ClaimWindow) return ClaimOutcome.TooOld;

            _owners[profileId] = clientId;
            return Save() ? ClaimOutcome.Claimed : ClaimOutcome.NotSaved;
        }
    }

    private void Refresh()
    {
        try
        {
            var info = new FileInfo(_path);
            if (!info.Exists)
            {
                _owners.Clear();
                _length = -1;
                return;
            }

            if (info.Length == _length && info.LastWriteTimeUtc == _written) return;

            var stored = JsonSerializer.Deserialize<StoredOwners>(File.ReadAllText(_path), Json);
            _owners = new Dictionary<string, string>(
                (stored?.Owners ?? []).Where(o => HostProfiles.IsProfileId(o.Key) && ClientReport.IsClientId(o.Value)),
                StringComparer.OrdinalIgnoreCase);
            _length = info.Length;
            _written = info.LastWriteTimeUtc;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
        }
    }

    private bool Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);

            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new StoredOwners { Owners = new(_owners) }, Json));
            File.Move(temp, _path, overwrite: true);

            var info = new FileInfo(_path);
            _length = info.Length;
            _written = info.LastWriteTimeUtc;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private sealed class StoredOwners
    {
        public int SchemaVersion { get; set; } = 1;

        public Dictionary<string, string> Owners { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }
}

public enum ClaimOutcome
{
    Claimed,
    OwnedByAnother,
    NoSuchProfile,
    TooOld,
    NotSaved,
}
