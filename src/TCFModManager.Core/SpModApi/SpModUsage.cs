using System.Globalization;
using System.Text.Json;
using TCFModManager.Core.Services;

namespace TCFModManager.Core.SpModApi;

// The limits on the requests of the last 24 hours (OPEN-102 Q13 and Q24, OPEN-107 Q2).
public static class SpModBudget
{
    // Automatic requests stop here.
    public const int AutomaticStops = 750;

    // A press asks the user first from here.
    public const int AsksFrom = 1200;

    // The day's limit: nothing is sent from here.
    public const int Stops = 2000;

    // On top of the limit, for requests the app can't count, such as another PC's on the connection.
    public const int Overflow = 500;
}

//
// The API requests of the last 24 hours, by the hour, for the app's daily limit: this copy of the app's,
// the other copies' on this PC, and what copies on the network have told it. Each copy keeps a file of
// its own in a folder they all read. Without a folder it is only held in memory.
//
public sealed class SpModUsage
{
    private static readonly TimeSpan Window = TimeSpan.FromHours(24);

    // Hours kept: the current one and every one that is still partly inside the window.
    private const int HoursKept = 25;

    private const int MostAnHour = 20_000;
    private const int MostCopies = 32;

    private static readonly TimeSpan ReadOthersEvery = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan SaveAfter = TimeSpan.FromSeconds(2);

    private readonly string? _folder;
    private readonly string _fileName;
    private readonly TimeProvider _clock;
    private readonly object _lock = new();
    private readonly object _saving = new();

    private readonly Dictionary<long, int> _mine = [];
    private readonly Dictionary<string, Dictionary<long, int>> _onThisPc = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<long, int>> _onTheNetwork = new(StringComparer.Ordinal);

    private DateTimeOffset _othersReadAt;
    private DateTimeOffset? _refusedUntil;
    private bool _countsNetwork;
    private bool _saveIsDue;
    private bool _dirty;

    public sealed class Saved
    {
        public string Id { get; set; } = "";
        public Dictionary<string, int> Hours { get; set; } = [];
        public Dictionary<string, Dictionary<string, int>> Network { get; set; } = [];
        public DateTimeOffset? RefusedUntil { get; set; }
    }

    // name tells the copies on this PC apart, such as the folder a copy keeps its data in.
    public SpModUsage(string? folder = null, string name = "", TimeProvider? clock = null)
    {
        _folder = folder;
        _clock = clock ?? TimeProvider.System;
        _fileName = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(name.ToUpperInvariant())))[..16] + ".json";
        Id = Guid.NewGuid().ToString("N");
        if (folder is not null) LoadMine();
    }

    public string Id { get; private set; }

    // Raised on any thread, after a request is counted or another copy's count comes in.
    public event EventHandler? Changed;

    // Whether what copies on the network say is part of the total.
    public bool CountsNetwork
    {
        get { lock (_lock) return _countsNetwork; }
        set
        {
            lock (_lock)
            {
                if (_countsNetwork == value) return;
                _countsNetwork = value;
            }

            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    // Until when sp-mod refuses this connection altogether, kept over a restart.
    public DateTimeOffset? RefusedUntil
    {
        get { lock (_lock) return _refusedUntil; }
        set
        {
            lock (_lock)
            {
                if (_refusedUntil == value) return;
                _refusedUntil = value;
                _dirty = true;
            }

            SaveSoon();
        }
    }

    public int Total => ThisPc + Network;

    public int ThisPc
    {
        get
        {
            ReadOthersOnThisPc();
            lock (_lock) return Sum(_mine) + _onThisPc.Values.Sum(Sum);
        }
    }

    public int Network
    {
        get { lock (_lock) return _countsNetwork ? _onTheNetwork.Values.Sum(Sum) : 0; }
    }

    // How many copies on the network have sent something in the last 24 hours.
    public int NetworkCopies
    {
        get { lock (_lock) return _countsNetwork ? _onTheNetwork.Values.Count(h => Sum(h) > 0) : 0; }
    }

    public void Sent()
    {
        lock (_lock)
        {
            var hour = HourNow();
            _mine[hour] = _mine.GetValueOrDefault(hour) + 1;
            _dirty = true;
        }

        SaveSoon();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // When the total is below limit again if nothing more is sent.
    public DateTimeOffset DropsBelow(int limit)
    {
        ReadOthersOnThisPc();

        lock (_lock)
        {
            var byHour = new SortedDictionary<long, int>();
            foreach (var hours in Counted())
            foreach (var (hour, count) in hours)
                if (IsKept(hour)) byHour[hour] = byHour.GetValueOrDefault(hour) + count;

            var left = byHour.Values.Sum();
            var at = _clock.GetUtcNow();
            foreach (var (hour, count) in byHour)
            {
                if (left < limit) break;
                left -= count;
                at = EndOf(hour);
            }

            return at;
        }
    }

    // ---- between copies on the network ----

    // Every copy on this PC, for the network.
    public string ToMessage()
    {
        ReadOthersOnThisPc();

        lock (_lock)
        {
            var copies = new Dictionary<string, Dictionary<string, int>> { [Id] = Written(_mine) };
            foreach (var (id, hours) in _onThisPc) copies[id] = Written(hours);
            return JsonSerializer.Serialize(new Message { V = 1, Copies = copies });
        }
    }

    public sealed class Message
    {
        public int V { get; set; }
        public Dictionary<string, Dictionary<string, int>> Copies { get; set; } = [];
    }

    // Takes in what another copy sent. Returns whether it names a copy not heard of before, or null when it can't be read.
    public bool? Heard(ReadOnlySpan<byte> message)
    {
        Message? said;
        try
        {
            said = JsonSerializer.Deserialize<Message>(message);
        }
        catch (JsonException)
        {
            return null;
        }

        if (said is not { V: 1, Copies.Count: > 0 and <= MostCopies }) return null;

        ReadOthersOnThisPc();
        var isNew = false;
        var changed = false;

        lock (_lock)
        {
            foreach (var (id, written) in said.Copies)
            {
                if (id.Length is 0 or > 64 || written is null || id == Id || _onThisPc.ContainsKey(id)) continue;

                if (!_onTheNetwork.TryGetValue(id, out var known))
                {
                    if (_onTheNetwork.Count >= MostCopies) continue;
                    _onTheNetwork[id] = known = [];
                    isNew = true;
                }

                foreach (var (hour, count) in Read(written))
                {
                    if (count <= known.GetValueOrDefault(hour)) continue;
                    known[hour] = count;
                    changed = true;
                }
            }

            if (changed) _dirty = true;
        }

        if (changed)
        {
            SaveSoon();
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return isNew;
    }

    // ---- the files ----

    private void LoadMine()
    {
        if (ReadFile(Path.Combine(_folder!, _fileName)) is not { } saved) return;

        if (saved.Id.Length > 0) Id = saved.Id;
        _refusedUntil = saved.RefusedUntil;
        foreach (var (hour, count) in Read(saved.Hours)) _mine[hour] = count;
        foreach (var (id, hours) in saved.Network.Take(MostCopies)) _onTheNetwork[id] = Read(hours);
    }

    private void ReadOthersOnThisPc()
    {
        if (_folder is null) return;

        lock (_lock)
        {
            var now = _clock.GetUtcNow();
            if (now - _othersReadAt < ReadOthersEvery && now >= _othersReadAt) return;
            _othersReadAt = now;

            try
            {
                if (!Directory.Exists(_folder)) return;

                foreach (var file in Directory.EnumerateFiles(_folder, "*.json").Take(MostCopies))
                {
                    if (string.Equals(Path.GetFileName(file), _fileName, StringComparison.OrdinalIgnoreCase)) continue;
                    if (ReadFile(file) is not { Id.Length: > 0 } saved || saved.Id == Id) continue;

                    _onThisPc[saved.Id] = Read(saved.Hours);
                    _onTheNetwork.Remove(saved.Id);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Debug("Http", $"couldn't read the other copies' request counts: {ex.Message}");
            }
        }
    }

    private static Saved? ReadFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return JsonSerializer.Deserialize<Saved>(stream);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            AppLog.Debug("Http", $"couldn't read {Path.GetFileName(path)}: {ex.Message}");
            return null;
        }
    }

    private void SaveSoon()
    {
        if (_folder is null) return;

        lock (_lock)
        {
            if (_saveIsDue) return;
            _saveIsDue = true;
        }

        _ = Task.Run(async () =>
        {
            await Task.Delay(SaveAfter).ConfigureAwait(false);
            Save();
        });
    }

    public void Save()
    {
        if (_folder is null) return;

        lock (_saving)
        {
            Saved saved;
            lock (_lock)
            {
                _saveIsDue = false;
                if (!_dirty) return;
                _dirty = false;
                Forget(_mine);
                foreach (var hours in _onTheNetwork.Values) Forget(hours);

                saved = new Saved
                {
                    Id = Id,
                    Hours = Written(_mine),
                    Network = _onTheNetwork.Where(c => c.Value.Count > 0).ToDictionary(c => c.Key, c => Written(c.Value)),
                    RefusedUntil = _refusedUntil,
                };
            }

            try
            {
                SafeFile.Write(Path.Combine(_folder, _fileName), stream => JsonSerializer.Serialize(stream, saved));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                lock (_lock) _dirty = true;
                AppLog.Debug("Http", $"couldn't save the request count: {ex.Message}");
            }
        }
    }

    // ---- hours ----

    private IEnumerable<Dictionary<long, int>> Counted() =>
        _countsNetwork ? [_mine, .. _onThisPc.Values, .. _onTheNetwork.Values] : [_mine, .. _onThisPc.Values];

    private long HourNow() => _clock.GetUtcNow().ToUnixTimeSeconds() / 3600;

    private bool IsKept(long hour) => HourNow() - hour is >= 0 and < HoursKept;

    // When an hour's requests are all more than 24 hours old.
    private static DateTimeOffset EndOf(long hour) => DateTimeOffset.FromUnixTimeSeconds((hour + 1) * 3600) + Window;

    private int Sum(Dictionary<long, int> hours) => hours.Where(h => IsKept(h.Key)).Sum(h => h.Value);

    private void Forget(Dictionary<long, int> hours)
    {
        foreach (var hour in hours.Keys.Where(h => !IsKept(h)).ToList()) hours.Remove(hour);
    }

    private Dictionary<string, int> Written(Dictionary<long, int> hours) =>
        hours.Where(h => IsKept(h.Key)).ToDictionary(h => h.Key.ToString(CultureInfo.InvariantCulture), h => h.Value);

    private Dictionary<long, int> Read(Dictionary<string, int> hours)
    {
        var read = new Dictionary<long, int>();
        foreach (var (key, count) in hours)
            if (long.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var hour) && IsKept(hour) && count > 0)
                read[hour] = Math.Min(count, MostAnHour);
        return read;
    }
}
