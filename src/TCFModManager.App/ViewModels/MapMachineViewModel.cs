using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using TCFModManager.App.Behaviors;
using TCFModManager.App.Localization;
using TCFModManager.App.Services;
using TCFModManager.Core.Models;
using TCFModManager.Core.ServerMap;
using TCFModManager.Core.Services;

namespace TCFModManager.App.ViewModels;

public sealed record MapModRow(string Name, string Detail, string Status, string Tone, string Icon)
{
    public bool HasStatus => Status.Length > 0;

    public bool HasDetail => Detail.Length > 0;
}

//
// One machine on the Server map page.
//
// Everything shown is computed from what the server sent and the list this install holds, so a
// language change re-reads it rather than leaving a card half in the old language.
//
public sealed class MapMachineViewModel : LocalizedViewModel
{
    private static string Text(string format, params object?[] values) =>
        LocalizationService.Text(format, values);

    private const int NeedsShown = 5;

    private MapMachine _machine = null!;
    private int _intervalSeconds;
    private ModList? _list;
    private MachineStanding? _standing;
    private IReadOnlyList<ReportedMod> _mods = [];
    private bool _allModsOpen;

    public MapMachineViewModel(MapMachine machine, int intervalSeconds, ModList? list)
    {
        Load(machine, intervalSeconds, list);

        ReviewCommand = new RelayCommand(() => { if (_list is not null) AppNavigation.ReviewList(_list.Id); });
        ShowAllModsCommand = new RelayCommand(() => AllModsOpen = true);
        CopyModListCommand = new RelayCommand(() => CopyText.Copy(ModListText()));
        CopyMissingCommand = new RelayCommand(() => CopyText.Copy(MissingText()));
    }

    public static string KeyOf(MapMachine machine) =>
        machine.FirstSeen == default
            ? "name:" + machine.DisplayName
            : machine.FirstSeen.UtcTicks.ToString(CultureInfo.InvariantCulture);

    public string Key => KeyOf(_machine);

    public void Update(MapMachine machine, int intervalSeconds, ModList? list)
    {
        var before = Shown();
        Load(machine, intervalSeconds, list);

        if (Shown() != before) OnPropertyChanged(string.Empty);
    }

    public void UseList(ModList? list) => Update(_machine, _intervalSeconds, list);

    private void Load(MapMachine machine, int intervalSeconds, ModList? list)
    {
        _machine = machine;
        _intervalSeconds = intervalSeconds;
        _list = list;
        _standing = list is null ? null : ServerMapMachines.StandingOf(list, machine);
        _mods = (machine.Mods ?? [])
            .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private string Shown() => string.Join('\u001f',
        DisplayName, IsYou, RoleGlyph, FactsText, PresenceGlyph, PresenceText, PresenceToolTip, Status,
        StatusText, HasHeadlessNote, CanReview, AllModsHeader,
        Rows(NeedRows), Rows(OnListRows), Rows(ExtraRows));

    private static string Rows(IEnumerable<MapModRow> rows) =>
        string.Join('\u001e', rows.Select(r => string.Join('\u001d', r.Name, r.Detail, r.Status, r.Tone, r.Icon)));

    public string DisplayName => _machine.DisplayName;

    public bool IsYou => _machine.IsYou;

    // The machine's own icon says what it mostly is: the host first, then a player, then a headless.
    public string RoleGlyph => _machine.Hosts ? "Server24" : _machine.Plays || !_machine.Headless ? "Desktop24" : "Bot24";

    public string FactsText
    {
        get
        {
            var roles = new List<string>();
            if (_machine.Hosts) roles.Add(Strings.ServerMap_RoleServer);
            if (_machine.Plays) roles.Add(Strings.ServerMap_RolePlayer);
            if (_machine.Headless) roles.Add(Strings.ServerMap_RoleHeadless);
            if (roles.Count == 0) roles.Add(Strings.ServerMap_RolePlayer);

            var parts = new List<string> { string.Join(Strings.Common_ListSeparator, roles) };

            if (!string.IsNullOrWhiteSpace(_machine.SptVersion))
                parts.Add(Text(Strings.ServerMap_DetailSptFormat, _machine.SptVersion));

            if (!string.IsNullOrWhiteSpace(_machine.AppVersion))
                parts.Add(Text(Strings.ServerMap_AppVersionFormat, _machine.AppVersion));

            return string.Join(Strings.ServerMap_FactsSeparator, parts);
        }
    }

    public MapPresence Presence => ServerMapMachines.PresenceOf(_machine, _intervalSeconds);

    public string PresenceGlyph => Presence switch
    {
        MapPresence.InGame => "Games24",
        MapPresence.AppOpen => "PlugConnected24",
        _ => "Clock24",
    };

    public string PresenceText => Presence switch
    {
        MapPresence.InGame => Strings.ServerMap_PresenceInGame,
        MapPresence.AppOpen => Strings.ServerMap_PresenceAppOpen,
        _ => SeenAgo(_machine.SecondsSinceSeen),
    };

    public string? PresenceToolTip => Presence == MapPresence.Away
        ? Text(Strings.ServerMap_LastSeenAtFormat,
            ClockText.DateAndTime(DateTimeOffset.Now.AddSeconds(-_machine.SecondsSinceSeen)))
        : null;

    //
    // The shared status vocabulary, so a machine reads the way a mod does everywhere else: green when
    // it has everything, amber when something needs updating, enabling or turning off, red when
    // something is missing, grey when it is not known.
    //
    public ModStatus Status
    {
        get
        {
            if (_standing is null) return ModStatus.Unknown;

            var counted = CountedNeeds();
            if (counted.Any(a => a.Kind == ModListActionKind.Install)) return ModStatus.NotInstalled;
            if (counted.Any(a => a.Kind is ModListActionKind.Update or ModListActionKind.Enable or ModListActionKind.Disable)) return ModStatus.UpdateAvailable;
            if (counted.Any(a => a.Kind == ModListActionKind.Manual)) return ModStatus.NoCompatibleVersion;
            return ModStatus.Installed;
        }
    }

    public string StatusGlyph => ModStatusDisplay.Glyph(Status);

    public string StatusText
    {
        get
        {
            if (_list is null) return Strings.ServerMap_StatusNoList;
            if (_machine.InventoryUnreadable) return Strings.ServerMap_StatusUnreadable;
            if (_standing is null) return Strings.ServerMap_StandingNotReported;

            var needs = CountedNeeds().Count;

            return needs == 0
                ? Strings.ServerMap_CardUpToDate(_standing.Expected, _standing.Expected, _list.Name)
                : Strings.ServerMap_CardNeeds(needs);
        }
    }

    // OPEN-44 Q13 (b): a headless that does not host is checked by scope only.
    public bool HasHeadlessNote => _standing is not null && _machine is { Headless: true, Plays: false, Hosts: false };

    //
    // On this machine's own card only, when it is behind a list a server served. Never on the host's
    // card: the host compares against the operator's own Local copy, and previewing that as their
    // own list would sweep every server mod off the box.
    //
    public bool CanReview =>
        IsYou && _list is { Origin: ModListOrigin.Server } && CountedNeeds().Count > 0 && !ServerAutoUpdater.KeepsUp(_list);

    public IRelayCommand ReviewCommand { get; }

    public IRelayCommand ShowAllModsCommand { get; }

    public IRelayCommand CopyModListCommand { get; }

    public IRelayCommand CopyMissingCommand { get; }

    public bool AllModsOpen
    {
        get => _allModsOpen;
        set
        {
            if (!SetProperty(ref _allModsOpen, value)) return;
            OnPropertyChanged(nameof(ShowsShortNeeds));
            OnPropertyChanged(nameof(HasMoreNeeds));
        }
    }

    public IReadOnlyList<MapModRow> NeedRows => NeedActions().Select(NeedRow).ToList();

    public IReadOnlyList<MapModRow> ShortNeedRows => NeedActions().Take(NeedsShown).Select(NeedRow).ToList();

    public bool HasNeeds => NeedActions().Count > 0;

    public bool ShowsShortNeeds => HasNeeds && !AllModsOpen;

    public bool HasMoreNeeds => NeedActions().Count > NeedsShown && !AllModsOpen;

    public string MoreNeedsText => Text(Strings.ServerMap_CardMoreFormat, NeedActions().Count - NeedsShown);

    public IReadOnlyList<MapModRow> OnListRows
    {
        get
        {
            if (_standing is null) return [];

            var needing = NeedActions()
                .Select(a => a.Installed?.Name)
                .OfType<string>()
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            return _mods
                .Where(m => !_standing.Extras.Contains(m) && !needing.Contains(m.Name))
                .Select(m => m.Disabled
                    ? new MapModRow(m.Name, ModDetail(m), "", "Disabled", ModListActionWording.DisabledGlyph)
                    : new MapModRow(m.Name, ModDetail(m), "", "Good", ModStatusDisplay.Glyph(ModStatus.Installed)))
                .ToList();
        }
    }

    public bool HasOnList => OnListRows.Count > 0;

    public IReadOnlyList<MapModRow> ExtraRows =>
        (_standing?.Extras ?? (IEnumerable<ReportedMod>)_mods)
            .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .Select(m => new MapModRow(m.Name, ModDetail(m), "", "Neutral", ModStatusDisplay.Glyph(ModStatus.Installed)))
            .ToList();

    public bool HasExtras => ExtraRows.Count > 0;

    public string ExtrasHeader => _standing is null ? Strings.ServerMap_GroupInstalled : Strings.ServerMap_GroupNotOnList;

    public bool HasAnyMods => HasNeeds || HasOnList || HasExtras;

    public string AllModsHeader => Text(Strings.ServerMap_AllModsFormat, NeedRows.Count + OnListRows.Count + ExtraRows.Count);

    private List<ModListAction> NeedActions()
    {
        if (_standing is null) return [];

        return _standing.Behind
            .Concat(_standing.Manual)
            .Concat(_standing.ScopedOff)
            .OrderBy(a => RemovedHere(a) ? 5 : a.Kind switch
            {
                ModListActionKind.Install => 0,
                ModListActionKind.Update => 1,
                ModListActionKind.Enable => 2,
                ModListActionKind.Manual => 3,
                _ => 4,
            })
            .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private bool RemovedHere(ModListAction action) => IsYou && ModListActionWording.RemovedHere(action);

    private List<ModListAction> CountedNeeds() => [.. NeedActions().Where(a => !RemovedHere(a))];

    private MapModRow NeedRow(ModListAction action)
    {
        var (status, tone, icon) = ModListActionWording.Status(action, RemovedHere(action));
        return new MapModRow(action.Name, "", status, tone, icon);
    }

    private string ModListText() =>
        string.Join(Environment.NewLine, _mods.Select(m => Text(Strings.ServerMap_CopyModLineFormat, m.Name, ModDetail(m))));

    private string MissingText() =>
        string.Join(Environment.NewLine, NeedRows.Select(r => Text(Strings.ServerMap_CopyNeedLineFormat, r.Name, r.Status)));

    private static string ModDetail(ReportedMod mod)
    {
        var version = string.IsNullOrWhiteSpace(mod.Version) ? Strings.Common_Unknown : mod.Version!;
        return mod.Disabled ? Text(Strings.ServerMap_ModDisabledFormat, version) : version;
    }

    private static string SeenAgo(long seconds)
    {
        var minutes = (int)Math.Min(int.MaxValue, seconds / 60);

        if (minutes < 60) return Strings.ServerMap_SeenMinutes(Math.Max(1, minutes));

        var hours = minutes / 60;
        if (hours < 48) return Strings.ServerMap_SeenHours(hours);

        return Strings.ServerMap_SeenDays(hours / 24);
    }
}
