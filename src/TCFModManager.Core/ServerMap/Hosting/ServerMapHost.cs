using System.Net;
using System.Text.Json;
using System.Web;

namespace TCFModManager.Core.ServerMap.Hosting;

public sealed record HostRequest(
    string Method,
    string Path,
    string? Query,
    IReadOnlyDictionary<string, string> Headers,
    byte[] Body,
    IPAddress? RemoteAddress);

public sealed record HostResponse(int StatusCode, string Body);

//
// What this machine's app answers to the players who connect (OPEN-101): the routes the Server Map
// addon answers on SPT's own port, read from the same files in data\ServerMap\.
//
//   GET  /hello      the only route without the key; the PC's name comes with the key only
//   GET  /list       the published list, byte for byte
//   POST /report     a machine says it is here; POST /withdraw takes it off
//   GET  /clients    the machines that report here
//   GET  /profile    one profile: ?id=<profile id>[&since=<written>]
//   GET  /profiles   the profile rules, the caller's own profiles and every profile's playlist
//   POST /claim      the caller just made this profile
//
public sealed class ServerMapHost : IDisposable
{
    public const string RoutePrefix = "/tcfservermap";

    public const int MaxBodyBytes = 1024 * 1024;

    private const int Protocol = ServerMapClient.SupportedProtocol;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private static readonly string[] Capabilities = ["hello", ServerMapClient.MapCapability, "profile", ServerMapClient.OwnersCapability, "app"];

    private readonly string _directory;
    private readonly string _profilesDirectory;
    private readonly string? _sptVersion;
    private readonly Func<DateTimeOffset> _now;
    private readonly MachineRegistry _machines;
    private readonly HostProfileOwners _owners;
    private readonly HostProfilePlaylists _playlists;

    public ServerMapHost(string directory, string profilesDirectory, string? sptVersion = null, Func<DateTimeOffset>? now = null)
    {
        _directory = directory;
        _profilesDirectory = profilesDirectory;
        _sptVersion = sptVersion;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _owners = new HostProfileOwners(directory);
        _playlists = new HostProfilePlaylists(directory);

        HostKey.Current(directory);
        _machines = new MachineRegistry(directory, _now);
    }

    public void Dispose() => _machines.Flush();

    public HostResponse Handle(HostRequest request)
    {
        if (!request.Path.StartsWith(RoutePrefix, StringComparison.OrdinalIgnoreCase)) return Error(404, "noRoute");

        var route = request.Path[RoutePrefix.Length..].ToLowerInvariant();

        if (HostSettings.Current(_directory).LanOnly && !LocalNetwork.IsLocal(request.RemoteAddress))
            return Reply(403, new { protocol = Protocol, reason = "lanOnly" });

        var hasKey = HostKey.Verify(HostKey.Current(_directory), Header(request, HostKey.HeaderName));
        if (route != "/hello" && !hasKey) return Error(401, "key");

        return (request.Method.ToUpperInvariant(), route) switch
        {
            ("GET", "/hello") => Hello(hasKey),
            ("GET", "/list") => List(),
            ("POST", "/report") => Report(request),
            ("POST", "/withdraw") => Withdraw(request),
            ("GET", "/clients") => Clients(request),
            ("GET", "/profile") => Profile(request),
            ("GET", "/profiles") => Profiles(request),
            ("POST", "/claim") => Claim(request),
            (_, "/hello" or "/list" or "/report" or "/withdraw" or "/clients" or "/profile" or "/profiles" or "/claim") => Error(405, "method"),
            _ => Error(404, "noRoute"),
        };
    }

    private HostResponse Hello(bool hasKey)
    {
        var published = ServedModList.Current(_directory);

        return Reply(200, new
        {
            protocol = Protocol,
            serverName = hasKey ? Environment.MachineName : null,
            sptVersion = _sptVersion,
            requiresKey = true,
            hasList = published is not null,
            listRevision = published?.Revision,
            listName = published?.Name,
            listEntryCount = published?.EntryCount,
            reportIntervalSeconds = MachineRegistry.IntervalSeconds,
            capabilities = published is null ? Capabilities : [.. Capabilities, "list"],
        });
    }

    private HostResponse List() =>
        ServedModList.Current(_directory) is { } published ? new HostResponse(200, published.Json) : Error(404, "noList");

    private HostResponse Report(HostRequest request)
    {
        if (request.Body.Length > MaxBodyBytes) return Error(413, "tooLarge");

        ClientReport? report;
        try
        {
            report = JsonSerializer.Deserialize<ClientReport>(request.Body, MachineRegistry.Json);
        }
        catch (JsonException)
        {
            return Error(400, "json");
        }

        if (report is null) return Error(400, "json");
        if (report.Protocol != Protocol) return Error(409, "protocol");

        var outcome = _machines.Report(report);
        return outcome.Accepted
            ? Reply(200, new { protocol = Protocol, intervalSeconds = MachineRegistry.IntervalSeconds, resend = outcome.Resend })
            : Error(400, outcome.Error ?? "report");
    }

    private HostResponse Withdraw(HostRequest request) =>
        TryReadStrings(request, out var values)
            ? Reply(200, new { protocol = Protocol, removed = _machines.Withdraw(values.GetValueOrDefault("clientId")) })
            : Error(400, "json");

    // Client ids stay here: with one, anybody holding the key could withdraw that machine.
    private HostResponse Clients(HostRequest request)
    {
        var you = Header(request, ServerMapClient.ClientHeaderName);
        var now = _now();

        return Reply(200, new
        {
            protocol = Protocol,
            serverTime = now,
            intervalSeconds = MachineRegistry.IntervalSeconds,
            clients = _machines.Snapshot().Select(c => new
            {
                isYou = you is not null && string.Equals(you, c.ClientId, StringComparison.OrdinalIgnoreCase),
                displayName = c.DisplayName,
                hosts = c.Hosts,
                plays = c.Plays,
                headless = c.Headless,
                gameRunning = c.GameRunning,
                sptVersion = c.SptVersion,
                appVersion = c.AppVersion,
                firstSeen = c.FirstSeen,
                lastSeen = c.LastSeen,
                secondsSinceSeen = (long)Math.Max(0, (now - c.LastSeen).TotalSeconds),
                inventoryReportedAt = c.InventoryReportedAt,
                mods = c.Mods,
            }),
        });
    }

    private HostResponse Profile(HostRequest request)
    {
        var query = HttpUtility.ParseQueryString(request.Query ?? string.Empty);
        var id = query["id"];
        if (!HostProfiles.IsProfileId(id)) return Error(400, "profileId");

        if (Rules(request).HideOtherProfiles && !_owners.IsOwner(id!, Header(request, ServerMapClient.ClientHeaderName)))
            return Reply(200, new { protocol = Protocol, profileId = id, hidden = true, profile = (object?)null });

        long? since = long.TryParse(query["since"], out var held) ? held : null;
        var read = HostProfiles.Read(_profilesDirectory, id!, since);

        var head = JsonSerializer.Serialize(new
        {
            protocol = Protocol,
            profileId = id,
            written = read.Written,
            unchanged = read.State == ProfileReadState.Unchanged,
            busy = read.State == ProfileReadState.Busy,
        });

        var profile = read.State == ProfileReadState.Found ? read.Json! : "null";

        return new HostResponse(200, head[..^1] + ",\"profile\":" + profile + "}");
    }

    private HostResponse Profiles(HostRequest request)
    {
        var rules = Rules(request);
        var owned = _owners.OwnedBy(Header(request, ServerMapClient.ClientHeaderName));

        return Reply(200, new
        {
            protocol = Protocol,
            hideOtherProfiles = rules.HideOtherProfiles,
            protectOtherProfiles = rules.ProtectOtherProfiles,
            owned,
            playlists = _playlists.Current()
                .Where(p => !rules.HideOtherProfiles || owned.Contains(p.Key, StringComparer.OrdinalIgnoreCase))
                .ToDictionary(p => p.Key, p => p.Value),
        });
    }

    private HostResponse Claim(HostRequest request)
    {
        if (!TryReadStrings(request, out var values)) return Error(400, "json");

        var clientId = values.GetValueOrDefault("clientId");
        var profileId = values.GetValueOrDefault("profileId");
        if (!ClientReport.IsClientId(clientId)) return Error(400, "clientId");
        if (!HostProfiles.IsProfileId(profileId)) return Error(400, "profileId");

        var outcome = _owners.Claim(profileId!, clientId!, HostProfiles.CreatedUtc(_profilesDirectory, profileId!), _now());

        return Reply(200, new
        {
            protocol = Protocol,
            claimed = outcome == ClaimOutcome.Claimed,
            reason = outcome switch
            {
                ClaimOutcome.Claimed => null,
                ClaimOutcome.OwnedByAnother => "ownedByAnother",
                ClaimOutcome.NoSuchProfile => "noSuchProfile",
                ClaimOutcome.TooOld => "tooOld",
                _ => "notSaved",
            },
        });
    }

    // The profile rules as they apply to the caller: none for this machine itself.
    private HostSettings Rules(HostRequest request) =>
        request.RemoteAddress is { } address && IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address)
            ? HostSettings.Defaults
            : HostSettings.Current(_directory);

    private static bool TryReadStrings(HostRequest request, out Dictionary<string, string> values)
    {
        values = [];
        try
        {
            using var document = JsonDocument.Parse(request.Body);
            foreach (var property in document.RootElement.EnumerateObject())
                if (property.Value.ValueKind == JsonValueKind.String) values[property.Name] = property.Value.GetString()!;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    private static string? Header(HostRequest request, string name) => request.Headers.GetValueOrDefault(name);

    private static HostResponse Reply(int status, object body) => new(status, JsonSerializer.Serialize(body, Json));

    private static HostResponse Error(int status, string error) => Reply(status, new { protocol = Protocol, error });
}
