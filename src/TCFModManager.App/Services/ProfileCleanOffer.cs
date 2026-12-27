using System.Text.RegularExpressions;
using TCFModManager.App.Localization;
using TCFModManager.App.ViewModels;
using TCFModManager.App.Views;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;

namespace TCFModManager.App.Services;

//
// OPEN-60: what mods about to go leave in this install's profiles - the items and traders (OPEN-53
// N7), the values their prepatches add (N8) - the question's part about it, and the clean of the
// profiles the user leaves ticked, run once the mods have gone.
//
internal sealed partial class ProfileCleanOffer
{
    public static readonly ProfileCleanOffer None = new();

    private string? _installPath;
    private ProfileCleanTargets? _targets;
    private IReadOnlyList<KeptMod>? _keep;
    private bool _now;
    private IReadOnlyList<(int Id, bool IsAddon, IReadOnlyList<string> Folders)> _recorded = [];

    public IReadOnlyList<ProfileLoss> Losses { get; private init; } = [];

    public IReadOnlyList<string> AddingValues { get; private init; } = [];

    public IReadOnlyList<(string Mod, IReadOnlyList<string> Values)> CantClean { get; private init; } = [];

    public IReadOnlyList<AskPick> Picks { get; private init; } = [];

    public bool Removing { get; private init; }

    public bool SptStripsOnStart { get; private init; }


    public bool Keeps => _keep is not null;

    public static bool KeepsContent() =>
        !SptServerKeeping.KeepsModdedContent(AppServices.SptEnvironment.InstalledVersion);

    public bool IsEmpty => Losses.Count == 0 && AddingValues.Count == 0 && Picks.Count == 0;

    public static async Task<ProfileCleanOffer> ForCardsAsync(IReadOnlyList<InstalledModCardViewModel> cards, bool removing)
    {
        var skip = LinkedProfiles.OnOtherLists();
        var losses = await ProfileItemsWarning.ForCardsAsync(cards);
        var mods = cards
            .Select(c => (c.DisplayTitle, (IReadOnlyList<string>)c.Entries
                .Where(e => e.Target == InstalledModTarget.Server && (removing || !e.IsDisabled))
                .SelectMany(e => e.AllGuids)
                .ToList()))
            .ToList();
        var offer = await BuildAsync(losses, mods, removing, skip);
        offer._recorded = [.. cards
            .Where(c => c is { IsAppManaged: true, ModId: not null, SharedFolderName: null })
            .Select(c => (c.ModId!.Value, c.IsAddon, (IReadOnlyList<string>)[.. c.Entries.Select(e => e.FolderPath)]))];
        return offer;
    }

    public static async Task<ProfileCleanOffer> ForListAsync(string installPath, IReadOnlyList<ModListAction> disabling, IReadOnlySet<string>? skip = null)
    {
        skip ??= LinkedProfiles.OnOtherLists();
        var losses = await ProfileItemsWarning.ForListAsync(installPath, disabling, skip);
        var mods = disabling
            .Where(a => a.Installed is { CanBeDisabled: true, IsDisabled: false, Guid.Length: > 0 })
            .Select(a => (a.Name, (IReadOnlyList<string>)[a.Installed!.Guid!]))
            .ToList();
        return await BuildAsync(losses, mods, removing: false, skip);
    }

    private static Task<ProfileCleanOffer> BuildAsync(
        IReadOnlyList<ProfileLoss> losses, IReadOnlyList<(string Mod, IReadOnlyList<string> Guids)> mods, bool removing, IReadOnlySet<string> skip)
    {
        var installPath = AppServices.SptEnvironment.InstallPath;
        if (string.IsNullOrWhiteSpace(installPath)) return Task.FromResult(new ProfileCleanOffer { Losses = losses, Removing = removing });

        return Task.Run(() =>
        {
            try
            {
                var values = ServerPrepatches.Values(installPath);
                var byMod = mods
                    .Select(m => (m.Mod, Values: values.Where(v => m.Guids.Contains(v.Guid, StringComparer.OrdinalIgnoreCase)).ToList()))
                    .Where(m => m.Values.Count > 0)
                    .ToList();

                var cleanable = byMod.SelectMany(m => m.Values).Where(v => ProfileCleaner.CanClean(v.EnumType)).ToList();
                var ids = KeepsContent()
                    ? losses.SelectMany(l => l.Things).Select(t => t.Id).ToHashSet(StringComparer.Ordinal)
                    : new HashSet<string>(StringComparer.Ordinal);
                var targets = ProfileCleanTargets.For(cleanable, ids);
                var plans = cleanable.Count > 0 || ids.Count > 0 ? ProfileCleaner.Plan(installPath, targets, skip) : [];

                return new ProfileCleanOffer
                {
                    _installPath = installPath,
                    _targets = targets,
                    _keep = KeepsContent() ? KeptMods(mods, losses, cleanable) : null,
                    Losses = losses,
                    AddingValues = [.. byMod.Select(m => m.Mod).Distinct()],
                    CantClean = [.. byMod
                        .Select(m => (m.Mod, (IReadOnlyList<string>)[.. m.Values.Where(v => !ProfileCleaner.CanClean(v.EnumType)).Select(v => v.Name).Distinct()]))
                        .Where(m => m.Item2.Count > 0)],
                    Picks = [.. plans.Select(p => new AskPick { Text = p.ProfileName, Detail = Describe(p.Things), Tag = p })],
                    Removing = removing,
                    SptStripsOnStart = plans.Count > 0 && KeepsContent() && ProfileFixActions.StripsOnStartFor(installPath),
                };
            }
            catch (Exception ex)
            {
                AppLog.Warn("Profiles", $"profile clean check failed: {ex.Message}");
                return new ProfileCleanOffer { Losses = losses, Removing = removing };
            }
        });
    }

    //
    // OPEN-60 C6: every profile against what is installed and turned on now - skills and bot roles
    // that neither SPT nor a mod still on adds. Null when SPT's own list of them can't be read.
    //
    public static Task<ProfileCleanOffer?> ForWhatIsGoneAsync(string installPath) => Task.Run(() =>
    {
        try
        {
            var skip = LinkedProfiles.OnOtherLists();
            if (ServerEnums.Names(installPath, ServerEnums.SkillTypes) is not { } skills
                || ServerEnums.Names(installPath, ServerEnums.WildSpawnType) is not { } roles)
            {
                return null;
            }

            var scanned = InstalledScan.Run(installPath).Where(m => m.Target == InstalledModTarget.Server).ToList();
            var on = scanned.Where(m => !m.IsDisabled).SelectMany(m => m.AllGuids).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var added = ServerPrepatches.Values(installPath).Where(v => on.Contains(v.Guid)).ToList();

            var targets = ProfileCleanTargets.Unknown(
                skills.Concat(added.Where(v => v.EnumType == ProfileCleaner.SkillTypes).Select(v => v.Name)).ToHashSet(StringComparer.Ordinal),
                roles.Concat(added.Where(v => v.EnumType == ProfileCleaner.WildSpawnType).Select(v => v.Name)).ToHashSet(StringComparer.Ordinal));

            var keeps = KeepsContent();
            IReadOnlyList<ProfileLoss> losses = [];
            IReadOnlyList<KeptMod> keep = [];
            if (keeps)
            {
                var off = scanned.Where(m => m.IsDisabled).ToList();
                string Display(string folder) => folder.Length == 0
                    ? Strings.ProfileKept_NoMod
                    : off.FirstOrDefault(m => string.Equals(System.IO.Path.GetFileName(m.FolderPath), folder, StringComparison.OrdinalIgnoreCase))?.Name ?? folder;
                IReadOnlyList<string> Guids(string folder) =>
                    [.. off.Where(m => string.Equals(System.IO.Path.GetFileName(m.FolderPath), folder, StringComparison.OrdinalIgnoreCase)).SelectMany(m => m.AllGuids)];

                var shipped = AppServices.InstallManifest.Snapshot().Mods.SelectMany(r => r.Files).ToList();
                var orphans = ProfileModItems.Orphans(installPath, AppLanguage.Current.TwoLetterISOLanguageName, shipped, skip);
                losses = [.. orphans.Select(l => l with { ModName = Display(l.ModName) })];
                keep = KeptMods(
                    [.. orphans.Where(l => l.ModName.Length > 0).Select(l => l.ModName).Distinct(StringComparer.OrdinalIgnoreCase).Select(f => (Display(f), Guids(f)))],
                    losses,
                    []);
                targets = targets with { Ids = orphans.SelectMany(l => l.Things).Select(t => t.Id).ToHashSet(StringComparer.Ordinal) };
            }

            var plans = ProfileCleaner.Plan(installPath, targets, skip);

            return new ProfileCleanOffer
            {
                _installPath = installPath,
                _targets = targets,
                _keep = keeps ? keep : null,
                _now = true,
                Losses = losses,
                Picks = [.. plans.Select(p => new AskPick { Text = p.ProfileName, Detail = Describe(p.Things), Tag = p })],
                SptStripsOnStart = plans.Count > 0 && keeps && ProfileFixActions.StripsOnStartFor(installPath),
            };
        }
        catch (Exception ex)
        {
            AppLog.Warn("Profiles", $"profile clean check failed: {ex.Message}");
            return (ProfileCleanOffer?)null;
        }
    });

    //
    // OPEN-97: the one clean-up window for what profiles hold from mods that are off or gone - from
    // Diagnose and from the Installed and Profile warnings. The sentence for the status line, or null.
    //
    public static async Task<string?> AskAndCleanAsync(string installPath, Action<bool> busy, Action<string?> say)
    {
        if (!await SptInUsePrompt.ClearAsync(installPath, ModInstallAction.CleanProfiles)) return null;

        busy(true);
        say(Strings.ProfileItems_Checking);
        ProfileCleanOffer? offer;
        try
        {
            offer = await ForWhatIsGoneAsync(installPath);
        }
        finally
        {
            busy(false);
        }

        if (offer is null) return Strings.ProfileClean_CantCheck;
        if (offer.Picks.Count == 0) return offer.Keeps ? Strings.ProfileClean_NothingFoundItems : Strings.ProfileClean_NothingFound;

        say(null);
        if (AskWindow.Show(new AskRequest
            {
                Title = Strings.ProfileClean_Title,
                Warning = offer.Keeps ? Strings.ProfileClean_FoundWarningItems : Strings.ProfileClean_FoundWarning,
                Lead = Strings.ProfileClean_Lead,
                Sections = offer.Sections,
                Picks = offer.PickList,
                Detail = offer.Notes,
                First = Strings.ProfileClean_Clean,
                Default = AskChoice.Cancel,
            }) != AskChoice.First)
        {
            return null;
        }

        if (ModInstallService.RunningBlockers(installPath) is { Count: > 0 } started)
            return ModInstallProblems.InstallInUse(started, ModInstallAction.CleanProfiles);

        busy(true);
        try
        {
            return await offer.CleanAsync() ?? Strings.ProfileClean_NoneTicked;
        }
        finally
        {
            busy(false);
        }
    }

    public string? AddingNote => AddingValues.Count == 0
        ? null
        : LocalizationService.Text(Removing ? Strings.ServerValues_RemoveNoteFormat : Strings.ServerValues_NoteFormat, TextLists.Join(AddingValues));

    public string? Warning => Losses.Count > 0
        ? KeepsContent() ? Strings.ProfileItems_Intro : Strings.ProfileItems_IntroSptKeeps
        : AddingNote;

    public IReadOnlyList<AskSection> Sections => Losses.Count > 0 ? [ProfileItemsWarning.Section(Losses)] : [];

    public IReadOnlyList<string> Notes
    {
        get
        {
            var notes = new List<string>();
            if (Losses.Count > 0 && AddingNote is { } adding) notes.Add(adding);
            notes.AddRange(CantClean.Select(c => LocalizationService.Text(Strings.ProfileClean_CantCleanFormat, c.Mod, TextLists.Join(c.Values))));
            if (SptStripsOnStart) notes.Add(Strings.ProfileClean_SptStripsWarning);
            return notes;
        }
    }

    public AskPicks? PickList => Picks.Count == 0
        ? null
        : new AskPicks(_now ? Strings.ProfileClean_HeadingNow : Strings.ProfileClean_Heading, Keeps ? Strings.ProfileClean_ExplainKept : Strings.ProfileClean_Explain, Picks);

    //
    // After the mods have gone: cleans the ticked profiles, all or none, after a backup of all of
    // them. What a mod that is still turned on has stays in. The sentence to add to the status line,
    // or null when nothing was ticked or nothing is left to take out.
    //
    public async Task<string?> CleanAsync()
    {
        var chosen = Picks.Where(p => p.IsChecked).Select(p => p.Tag).OfType<ProfileCleanPlan>().ToList();
        if (chosen.Count == 0 || _installPath is not { } installPath || _targets is not { } targets) return null;

        var result = await Task.Run(() =>
        {
            var keep = _keep;
            if (!_now)
            {
                targets = WithoutWhatStays(installPath, targets);
                keep = keep?.Select(m => m with
                {
                    Ids = m.Ids.Where(targets.Ids.Contains).ToHashSet(StringComparer.Ordinal),
                    Skills = m.Skills.Where(targets.Skill).ToHashSet(StringComparer.Ordinal),
                }).ToList();

                var left = ProfileCleaner.Plan(installPath, targets).Select(p => p.ProfilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
                chosen.RemoveAll(p => !left.Contains(p.ProfilePath));
            }

            return ProfileCleaner.Clean(installPath, chosen, targets, AppServices.ProfileBackups, keep is null ? null : new ProfileKeep(keep, DateTimeOffset.UtcNow));
        });

        if (!_now && result is { Failure: null, Cleaned.Count: 0 }) return null;

        if (result.Failure is null && result.Cleaned.Count > 0) ShowReport(result.Cleaned);

        return result.Failure switch
        {
            null => Strings.ProfileClean_Done(result.Cleaned.Count, result.Cleaned.Count),
            ProfileCleanFailure.BackupFailed => Strings.ProfileClean_BackupFailed,
            _ => LocalizationService.Text(Strings.ProfileClean_FailedFormat, result.FailedProfile ?? string.Empty),
        };
    }

    private ProfileCleanTargets WithoutWhatStays(string installPath, ProfileCleanTargets targets)
    {
        var records = AppServices.InstallManifest.Snapshot().Mods;
        var removed = _recorded
            .Where(r => !records.Any(m => m.ModId == r.Id && m.IsAddon == r.IsAddon))
            .SelectMany(r => r.Folders)
            .ToList();
        var turnedOn = InstalledScan.Run(installPath)
            .Where(m => m.Target == InstalledModTarget.Server && !m.IsDisabled && !removed.Contains(m.FolderPath, StringComparer.OrdinalIgnoreCase))
            .SelectMany(m => m.AllGuids)
            .ToList();

        return targets.WithoutWhatStays(installPath, turnedOn, removed, records.SelectMany(r => r.Files));
    }

    private static IReadOnlyList<KeptMod> KeptMods(
        IReadOnlyList<(string Mod, IReadOnlyList<string> Guids)> mods, IReadOnlyList<ProfileLoss> losses, IReadOnlyList<PrepatchValue> cleanable) =>
        [.. mods
            .GroupBy(m => m.Mod, StringComparer.Ordinal)
            .Select(g =>
            {
                var guids = g.SelectMany(m => m.Guids).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                return new KeptMod(
                    g.Key,
                    guids,
                    losses.Where(l => l.ModName == g.Key).SelectMany(l => l.Things).Select(t => t.Id).ToHashSet(StringComparer.Ordinal),
                    cleanable
                        .Where(v => v.EnumType == ProfileCleaner.SkillTypes && guids.Contains(v.Guid, StringComparer.OrdinalIgnoreCase))
                        .Select(v => v.Name)
                        .ToHashSet(StringComparer.Ordinal));
            })
            .Where(m => m.Ids.Count > 0 || m.Skills.Count > 0)];

    // What went from each profile, a line per profile opening to every skill, bot role, trader and item.
    private void ShowReport(IReadOnlyList<ProfileCleanPlan> cleaned)
    {
        var names = Losses
            .SelectMany(l => l.Things)
            .Where(t => t.Name is not null)
            .GroupBy(t => t.Id, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Name!, StringComparer.Ordinal);

        var detail = new List<string> { LocalizationService.Text(Strings.ProfileClean_ReportBackupFormat, Strings.Nav_Options, Strings.Profiles_Header) };

        AskWindow.Show(new AskRequest
        {
            Title = Strings.ProfileClean_ReportTitle,
            Lead = Keeps ? Strings.ProfileClean_ReportLeadKept : Strings.ProfileClean_ReportLead,
            Sections = [AskSection.WithDetails(null, [.. cleaned
                .OrderBy(p => p.ProfileName, StringComparer.CurrentCultureIgnoreCase)
                .Select(p => new AskLine(
                    LocalizationService.Text(Strings.ProfileClean_ReportLineFormat, p.ProfileName, Describe(p.Things)),
                    Every(p.Things, names)))])],
            Detail = detail,
            First = Strings.Common_Close,
            Cancel = null,
        });
    }

    private static IReadOnlyList<string> Every(IReadOnlyList<ProfileCleanThing> things, IReadOnlyDictionary<string, string> names)
    {
        string Named(string id) => names.TryGetValue(id, out var name) ? name : LocalizationService.Text(Strings.ProfileItems_UnnamedFormat, id);

        return
        [
            .. things.Where(t => t.Kind == ProfileCleanKind.Skill)
                .Select(t => LocalizationService.Text(Strings.ProfileClean_SkillFormat, Spaced(t.Value))),
            .. things.Where(t => t.Kind == ProfileCleanKind.BotRole)
                .Select(t => LocalizationService.Text(Strings.ProfileClean_DeathCauseFormat, Spaced(t.Value))),
            .. things.Where(t => t.Kind == ProfileCleanKind.Trader)
                .Select(t => LocalizationService.Text(Strings.ProfileItems_TraderFormat, Named(t.Value)))
                .Order(StringComparer.CurrentCultureIgnoreCase),
            .. things.Where(t => t.Kind == ProfileCleanKind.Item)
                .Select(t => t.Count > 1 ? LocalizationService.Text(Strings.ProfileItems_ItemCountFormat, Named(t.Value), t.Count) : Named(t.Value))
                .Order(StringComparer.CurrentCultureIgnoreCase),
        ];
    }

    private static string Describe(IReadOnlyList<ProfileCleanThing> things)
    {
        var parts = new List<string>();

        var skills = things.Where(t => t.Kind == ProfileCleanKind.Skill).Select(t => Spaced(t.Value)).ToList();
        if (skills.Count > 0) parts.Add(LocalizationService.Text(Strings.ProfileClean_SkillsFormat, TextLists.Join(skills)));

        var roles = things.Where(t => t.Kind == ProfileCleanKind.BotRole).Select(t => Spaced(t.Value)).ToList();
        if (roles.Count > 0) parts.Add(LocalizationService.Text(Strings.ProfileClean_DeathCauseFormat, TextLists.Join(roles)));

        var items = things.Where(t => t.Kind == ProfileCleanKind.Item).Sum(t => t.Count);
        if (items > 0) parts.Add(Strings.ProfileItems_Items(items, items));

        var traders = things.Count(t => t.Kind == ProfileCleanKind.Trader);
        if (traders > 0) parts.Add(Strings.ProfileItems_Traders(traders, traders));

        return string.Join(Strings.Common_ListSeparator, parts);
    }

    private static string Spaced(string name) => WordBreak().Replace(name, " ");

    [GeneratedRegex("(?<=[a-z])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])")]
    private static partial Regex WordBreak();
}
