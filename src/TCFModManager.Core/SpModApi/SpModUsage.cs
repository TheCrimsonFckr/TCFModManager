using System.Globalization;
using System.Text.Json;
using TCFModManager.Core.Services;

namespace TCFModManager.Core.SpModApi;

// The limits on the requests of the last 24 hours (OPEN-102 Q13 and Q24, OPEN-107 Q2 and Q15), where sp-mod bans a
// connection past 1,500.
public static class SpModBudget
{
    // Automatic requests stop here.
    public const int AutomaticStops = 450;

    // A press asks the user first from here.
    public const int AsksFrom = 720;

    // The day's limit: nothing is sent from here.
    public const int Stops = 1200;

    // On top of the limit, for requests the app can't count, such as another PC's on the connection.
    public const int Overflow = 300;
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

    // The last hour is kept in stretches of five minutes: the current one and every one still partly inside it.
    private const int StretchSeconds = 300;
    private const int StretchesKept = 13;

    // The last minute in slices of five seconds, the same way.
    private const int SliceSeconds = 5;
    private const int SlicesKept = 13;

    // The last second a DateTimeOffset can hold.
    private const long LastSecond = 253_402_300_799;

    private const int MostAnHour = 20_000;
    private const int MostCopies = 32;

    private static readonly TimeSpan ReadOthersEvery = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ReadOthersEveryForTheMinute = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan SaveAfter = TimeSpan.FromSeconds(1);

    private readonly string? _folder;
    private readonly string? _ownFolder;
    private readonly string _fileName;
    private readonly TimeProvider _clock;
    private readonly object _lock = new();
    private readonly object _saving = new();

    private readonly Dictionary<long, int> _mine = [];
    private readonly Dictionary<string, Dictionary<long, int>> _onThisPc = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<long, int>> _onTheNetwork = new(StringComparer.Ordinal);

    // By copy, this one included. A copy from before v2.1.1 doesn't say.
    private readonly Dictionary<string, Dictionary<long, int>> _lastHour = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<long, int>> _lastMinute = new(StringComparer.Ordinal);

    // By copy on the network, how many seconds its clock is behind this PC's (OPEN-107 S14).
    private readonly Dictionary<string, long> _behind = new(StringComparer.Ordinal);

    private DateTimeOffset _othersReadAt;
    private DateTimeOffset? _refusedUntil;
    private bool _countsNetwork;
    private bool _saveIsDue;
    private bool _dirty;
    private bool _isOff;
    private bool? _networkChoice;

    public sealed class Saved
    {
        public string Id { get; set; } = "";
        public Dictionary<string, int> Hours { get; set; } = [];
        public Dictionary<string, int> LastHour { get; set; } = [];
        public Dictionary<string, int> LastMinute { get; set; } = [];
        public Dictionary<string, Dictionary<string, int>> Network { get; set; } = [];
        public DateTimeOffset? RefusedUntil { get; set; }
    }

    // name tells the copies on this PC apart, such as the folder a copy keeps its data in. ownFolder is
    // where this copy alone looks for its off file.
    public SpModUsage(string? folder = null, string name = "", TimeProvider? clock = null, string? ownFolder = null)
    {
        _folder = folder;
        _ownFolder = ownFolder;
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

    // While a file of this name is in this copy's own folder, it asks sp-mod for nothing (OPEN-107 Q13).
    // Other copies go by their own. It can be made and deleted by hand too.
    public const string OffFileName = "spModOff";

    // Looks at the file each time, so one made by hand counts for the very next request.
    public bool IsOff
    {
        get
        {
            lock (_lock)
                if (_isOff) return true;

            return _ownFolder is not null && File.Exists(Path.Combine(_ownFolder, OffFileName));
        }
    }

    // Until it is switched on again, or only until this copy closes when the file can't be made.
    public void SwitchOff(bool off)
    {
        var isKept = _ownFolder is not null && KeepOff(_ownFolder, off);
        lock (_lock) _isOff = off && !isKept;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static bool KeepOff(string folder, bool off)
    {
        var path = Path.Combine(folder, OffFileName);
        try
        {
            if (off)
            {
                Directory.CreateDirectory(folder);
                File.WriteAllText(path, "");
            }
            else File.Delete(path);

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("Http", $"couldn't {(off ? "make" : "delete")} {path}: {ex.Message}");
            return false;
        }
    }

    // Holds "on" or "off", for whether every copy on this PC counts other PCs (OPEN-107 Q14).
    public const string NetworkFileName = "network";

    // What was last chosen in any copy on this PC. Null when nothing was, or the file can't be read.
    public bool? NetworkChoice
    {
        get
        {
            lock (_lock)
                if (_networkChoice is { } here) return here;

            if (_folder is null) return null;

            try
            {
                var path = Path.Combine(_folder, NetworkFileName);
                if (!File.Exists(path)) return null;
                using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                return reader.ReadToEnd().Trim().ToLowerInvariant() switch { "on" => true, "off" => false, _ => null };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Debug("Http", $"couldn't read whether other PCs are counted: {ex.Message}");
                return null;
            }
        }
    }

    // For every copy on this PC. Only for this one, and until it closes, when the file can't be written.
    public void ChooseNetwork(bool counts)
    {
        var isKept = _folder is not null && KeepNetworkChoice(_folder, counts);
        lock (_lock) _networkChoice = isKept ? null : counts;
    }

    private static bool KeepNetworkChoice(string folder, bool counts)
    {
        var path = Path.Combine(folder, NetworkFileName);
        try
        {
            Directory.CreateDirectory(folder);
            SafeFile.WriteText(path, counts ? "on" : "off");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("Http", $"couldn't write {path}: {ex.Message}");
            return false;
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

    // The part of the total sent in the last hour, to within five minutes.
    public int LastHour
    {
        get
        {
            ReadOthersOnThisPc();
            lock (_lock)
            {
                var copies = _onThisPc.Append(KeyValuePair.Create(Id, _mine));
                return (_countsNetwork ? copies.Concat(_onTheNetwork) : copies).Sum(copy => LastHourOf(copy.Key, copy.Value));
            }
        }
    }

    // The clock's own hour, for a copy that doesn't say.
    private int LastHourOf(string id, Dictionary<long, int> hours)
    {
        var stretches = _lastHour.GetValueOrDefault(id)?.Where(s => IsInLastHour(s.Key)).ToList();
        return stretches is { Count: > 0 } ? stretches.Sum(s => s.Value) : hours.GetValueOrDefault(HourNow());
    }

    // What the other copies sent in the last minute, and when each slice of it is a minute old.
    public IReadOnlyList<(DateTimeOffset LeavesAt, int Count)> OthersLastMinute()
    {
        ReadOthersOnThisPc(ReadOthersEveryForTheMinute);

        lock (_lock)
        {
            var latest = EndOfSlice(SliceNow());
            return
            [
                .. (_countsNetwork ? _onThisPc.Keys.Concat(_onTheNetwork.Keys) : _onThisPc.Keys)
                    .SelectMany(id => _lastMinute.GetValueOrDefault(id) ?? [])
                    .Where(s => IsInLastMinute(s.Key))
                    .Select(s => (EndOfSlice(s.Key) is var leaves && leaves < latest ? leaves : latest, s.Value)),
            ];
        }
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

            AddOne(_lastHour, StretchNow());
            AddOne(_lastMinute, SliceNow());
            _dirty = true;
        }

        SaveSoon();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void AddOne(Dictionary<string, Dictionary<long, int>> counts, long at)
    {
        if (!counts.TryGetValue(Id, out var mine)) counts[Id] = mine = [];
        mine[at] = mine.GetValueOrDefault(at) + 1;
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

    // Every copy on this PC, for the network. asks has the other PCs answer straight away.
    public string ToMessage(bool asks = false)
    {
        ReadOthersOnThisPc(ReadOthersEveryForTheMinute);

        lock (_lock)
        {
            var copies = new Dictionary<string, Dictionary<string, int>> { [Id] = Written(_mine) };
            foreach (var (id, hours) in _onThisPc) copies[id] = Written(hours);
            return JsonSerializer.Serialize(new Message
            {
                V = 1,
                Asks = asks,
                Now = _clock.GetUtcNow().ToUnixTimeSeconds(),
                Copies = copies,
                LastHour = copies.Keys.Where(_lastHour.ContainsKey).ToDictionary(id => id, id => Written(_lastHour[id], IsInLastHour)),
                LastMinute = copies.Keys.Where(_lastMinute.ContainsKey).ToDictionary(id => id, id => Written(_lastMinute[id], IsInLastMinute)),
            });
        }
    }

    public sealed class Message
    {
        public int V { get; set; }
        public bool Asks { get; set; }

        // The sender's clock, in seconds. A copy on v2.1.2 or older doesn't say.
        public long? Now { get; set; }
        public Dictionary<string, Dictionary<string, int>> Copies { get; set; } = [];
        public Dictionary<string, Dictionary<string, int>>? LastHour { get; set; }
        public Dictionary<string, Dictionary<string, int>>? LastMinute { get; set; }
    }

    // Takes in what another copy sent. Returns whether to answer it, as another PC asks or it names a copy not
    // heard of before, or null when it can't be read.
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

                changed |= AddHours(known, Read(written));
                var behind = BehindBy(id, said.Now);
                TakeIn(_lastHour, id, said.LastHour, behind, StretchSeconds, IsInLastHour);
                TakeIn(_lastMinute, id, said.LastMinute, behind, SliceSeconds, IsInLastMinute);
            }

            if (changed) _dirty = true;
        }

        if (changed)
        {
            SaveSoon();
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return isNew || (said.Asks && !said.Copies.ContainsKey(Id));
    }

    private static bool AddHours(Dictionary<long, int> known, Dictionary<long, int> said)
    {
        var changed = false;
        foreach (var (hour, count) in said)
        {
            if (count <= known.GetValueOrDefault(hour)) continue;
            known[hour] = count;
            changed = true;
        }

        return changed;
    }

    // The same number until it is a slice or more out, so that a slice heard twice is put in the same place.
    private long BehindBy(string id, long? theirNow)
    {
        if (theirNow is not (>= 0 and <= LastSecond)) return 0;

        var behind = _clock.GetUtcNow().ToUnixTimeSeconds() - theirNow.Value;
        if (_behind.TryGetValue(id, out var before) && Math.Abs(behind - before) < SliceSeconds) return before;

        _behind[id] = behind;
        _lastHour.Remove(id);
        _lastMinute.Remove(id);
        if (Math.Abs(behind) >= 60)
            AppLog.Info("Http", $"the clock of another PC on this network is {Math.Abs(behind)} s {(behind > 0 ? "behind" : "ahead of")} this one's; its last minute is moved to match");
        return behind;
    }

    private static void TakeIn(
        Dictionary<string, Dictionary<long, int>> counts, string id, Dictionary<string, Dictionary<string, int>>? said,
        long behind, int seconds, Func<long, bool> isKept)
    {
        if (said?.GetValueOrDefault(id) is not { } written) return;

        var moved = (long)Math.Round(behind / (double)seconds);
        if (!counts.TryGetValue(id, out var known)) counts[id] = known = [];
        Forget(known, isKept);
        foreach (var (at, count) in Read(written, at => isKept(at + moved)))
            known[at + moved] = Math.Max(count, known.GetValueOrDefault(at + moved));
    }

    // ---- the files ----

    private void LoadMine()
    {
        if (ReadFile(Path.Combine(_folder!, _fileName)) is not { } saved) return;

        if (saved.Id.Length > 0) Id = saved.Id;
        _refusedUntil = saved.RefusedUntil;
        foreach (var (hour, count) in Read(saved.Hours)) _mine[hour] = count;
        _lastHour[Id] = Read(saved.LastHour, IsInLastHour);
        _lastMinute[Id] = Read(saved.LastMinute, IsInLastMinute);
        foreach (var (id, hours) in saved.Network.Take(MostCopies)) _onTheNetwork[id] = Read(hours);
    }

    private void ReadOthersOnThisPc() => ReadOthersOnThisPc(ReadOthersEvery);

    private void ReadOthersOnThisPc(TimeSpan every)
    {
        if (_folder is null) return;

        lock (_lock)
        {
            var now = _clock.GetUtcNow();
            if (now - _othersReadAt < every && now >= _othersReadAt) return;
            _othersReadAt = now;

            try
            {
                if (!Directory.Exists(_folder)) return;

                var heardByOthers = new List<KeyValuePair<string, Dictionary<string, int>>>();
                foreach (var file in Directory.EnumerateFiles(_folder, "*.json").Take(MostCopies))
                {
                    if (string.Equals(Path.GetFileName(file), _fileName, StringComparison.OrdinalIgnoreCase)) continue;
                    if (ReadFile(file) is not { Id.Length: > 0 } saved || saved.Id == Id) continue;

                    _onThisPc[saved.Id] = Read(saved.Hours);
                    _lastHour[saved.Id] = Read(saved.LastHour, IsInLastHour);
                    _lastMinute[saved.Id] = Read(saved.LastMinute, IsInLastMinute);
                    _onTheNetwork.Remove(saved.Id);
                    heardByOthers.AddRange(saved.Network);
                }

                foreach (var (id, written) in heardByOthers)
                {
                    if (id == Id || _onThisPc.ContainsKey(id) || Read(written) is not { Count: > 0 } hours) continue;

                    if (!_onTheNetwork.TryGetValue(id, out var known))
                    {
                        if (_onTheNetwork.Count >= MostCopies) continue;
                        _onTheNetwork[id] = known = [];
                    }

                    AddHours(known, hours);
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
                var stretches = _lastHour.GetValueOrDefault(Id) ?? [];
                var slices = _lastMinute.GetValueOrDefault(Id) ?? [];
                Forget(stretches, IsInLastHour);
                Forget(slices, IsInLastMinute);
                foreach (var hours in _onTheNetwork.Values) Forget(hours);

                saved = new Saved
                {
                    Id = Id,
                    Hours = Written(_mine),
                    LastHour = Written(stretches, IsInLastHour),
                    LastMinute = Written(slices, IsInLastMinute),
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

    private long StretchNow() => _clock.GetUtcNow().ToUnixTimeSeconds() / StretchSeconds;

    private bool IsInLastHour(long stretch) => StretchNow() - stretch is >= 0 and < StretchesKept;

    private long SliceNow() => _clock.GetUtcNow().ToUnixTimeSeconds() / SliceSeconds;

    // One still to come is from a PC whose clock is up to a minute ahead.
    private bool IsInLastMinute(long slice) => SliceNow() - slice is > -SlicesKept and < SlicesKept;

    private static DateTimeOffset EndOfSlice(long slice) =>
        DateTimeOffset.FromUnixTimeSeconds((slice + 1) * SliceSeconds) + TimeSpan.FromMinutes(1);

    private bool IsKept(long hour) => HourNow() - hour is >= 0 and < HoursKept;

    // When an hour's requests are all more than 24 hours old.
    private static DateTimeOffset EndOf(long hour) => DateTimeOffset.FromUnixTimeSeconds((hour + 1) * 3600) + Window;

    private int Sum(Dictionary<long, int> hours) => hours.Where(h => IsKept(h.Key)).Sum(h => h.Value);

    private void Forget(Dictionary<long, int> hours) => Forget(hours, IsKept);

    private static void Forget(Dictionary<long, int> counts, Func<long, bool> isKept)
    {
        foreach (var at in counts.Keys.Where(k => !isKept(k)).ToList()) counts.Remove(at);
    }

    private Dictionary<string, int> Written(Dictionary<long, int> hours) => Written(hours, IsKept);

    private static Dictionary<string, int> Written(Dictionary<long, int> counts, Func<long, bool> isKept) =>
        counts.Where(h => isKept(h.Key)).ToDictionary(h => h.Key.ToString(CultureInfo.InvariantCulture), h => h.Value);

    private Dictionary<long, int> Read(Dictionary<string, int> hours) => Read(hours, IsKept);

    private static Dictionary<long, int> Read(Dictionary<string, int> hours, Func<long, bool> isKept)
    {
        var read = new Dictionary<long, int>();
        foreach (var (key, count) in hours)
            if (long.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var hour) && isKept(hour) && count > 0)
                read[hour] = Math.Min(count, MostAnHour);
        return read;
    }
}
