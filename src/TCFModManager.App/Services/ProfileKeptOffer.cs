using TCFModManager.App.Localization;
using TCFModManager.App.Views;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;

namespace TCFModManager.App.Services;

//
// OPEN-96: what a profile clean kept, offered back when its mod returns or from Diagnose - skills,
// traders and builds where they were, items by mail. Never put back without asking.
//
internal sealed class ProfileKeptOffer
{
    public static readonly ProfileKeptOffer None = new();

    private string? _installPath;
    private bool _reported;

    public IReadOnlyList<KeptProfile> Profiles { get; private init; } = [];

    public bool IsEmpty => Profiles.Count == 0;

    public static Task<ProfileKeptOffer> ForModsAsync(IEnumerable<string> guids)
    {
        var wanted = guids.Where(g => !string.IsNullOrWhiteSpace(g)).ToList();
        return wanted.Count == 0 ? Task.FromResult(None) : FindAsync(entries => ProfileKeptContent.ForMods(entries, wanted));
    }

    // Mods known by GUID and by folder name: the GUIDs of the server mods in those folders count too.
    public static async Task<ProfileKeptOffer> ForModsAsync(IEnumerable<string?> guids, IEnumerable<string> folders)
    {
        var installPath = AppServices.SptEnvironment.InstallPath;
        var names = folders.Where(f => !string.IsNullOrWhiteSpace(f)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var all = guids.OfType<string>().ToList();
        if (names.Count > 0)
        {
            all.AddRange(await Task.Run(() => InstalledScan.Run(installPath)
                .Where(m => m.Target == InstalledModTarget.Server && names.Contains(System.IO.Path.GetFileName(m.FolderPath)))
                .SelectMany(m => m.AllGuids)
                .ToList()));
        }

        return await ForModsAsync(all);
    }

    public static Task<ProfileKeptOffer> AllAsync() => FindAsync(entries => entries);

    // OPEN-97: one profile, by its id (its file name).
    public static Task<ProfileKeptOffer> ForProfileAsync(string profileId) =>
        string.IsNullOrWhiteSpace(profileId)
            ? Task.FromResult(None)
            : FindAsync(entries => entries, p => string.Equals(System.IO.Path.GetFileNameWithoutExtension(p.ProfilePath), profileId, StringComparison.OrdinalIgnoreCase));

    private static Task<ProfileKeptOffer> FindAsync(Func<IReadOnlyList<KeptEntry>, IReadOnlyList<KeptEntry>> which, Func<KeptProfile, bool>? profile = null)
    {
        var installPath = AppServices.SptEnvironment.InstallPath;
        if (string.IsNullOrWhiteSpace(installPath)) return Task.FromResult(None);
        var skip = LinkedProfiles.OnOtherLists();

        return Task.Run(() =>
        {
            try
            {
                var found = ProfileKeptContent.Find(installPath, which, skip).Where(p => profile?.Invoke(p) ?? true).ToList();
                return found.Count == 0 ? None : new ProfileKeptOffer { _installPath = installPath, Profiles = found };
            }
            catch (Exception ex)
            {
                AppLog.Warn("Profiles", $"kept content check failed: {ex.Message}");
                return None;
            }
        });
    }

    //
    // Asks, then puts back the ticked profiles after a backup of all of them. The sentence for the
    // status line, or null when there was nothing to offer or the user said no.
    //
    public async Task<string?> OfferAsync()
    {
        if (IsEmpty || _installPath is not { } installPath) return null;

        var picks = Profiles
            .Select(p => new AskPick { Text = p.ProfileName, Detail = string.Join(Environment.NewLine, p.Entries.Select(Describe)), Tag = p })
            .ToList();
        if (AskWindow.Show(new AskRequest
            {
                Title = Strings.ProfileKept_Title,
                Warning = Strings.ProfileKept_Warning,
                Lead = Strings.ProfileKept_Lead,
                Picks = new AskPicks(Strings.ProfileKept_Heading, null, picks),
                Detail = [Strings.ProfileKept_Note],
                First = Strings.ProfileKept_PutBack,
                Cancel = Strings.ProfileKept_NotNow,
            }) != AskChoice.First)
        {
            return null;
        }

        var chosen = picks.Where(p => p.IsChecked).Select(p => p.Tag).OfType<KeptProfile>().ToList();
        if (chosen.Count == 0) return null;

        if (ModInstallService.RunningBlockers(installPath) is { Count: > 0 } started)
            return ModInstallProblems.InstallInUse(started, ModInstallAction.PutBackProfiles);

        var result = await Task.Run(() => ProfileKeptContent.PutBack(installPath, chosen, MailText, AppServices.ProfileBackups, DateTimeOffset.UtcNow));
        if (result.Failure is null && result.Done.Count > 0)
        {
            ShowReport(result.Done);
            _reported = true;
        }

        return result.Failure switch
        {
            null => Strings.ProfileKept_Done(result.Done.Count, result.Done.Count),
            PutBackFailure.BackupFailed => Strings.ProfileKept_BackupFailed,
            _ => LocalizationService.Text(Strings.ProfileKept_FailedFormat, result.FailedProfile ?? string.Empty),
        };
    }

    // OfferAsync for when there is no status line to tell: a failure is said in a window.
    public async Task OfferInWindowAsync()
    {
        if (await OfferAsync() is not { } said || _reported) return;

        AskWindow.Show(new AskRequest { Title = Strings.ProfileKept_Title, Lead = said, First = Strings.Common_Close, Cancel = null });
    }

    private static string MailText(string mod) =>
        mod.Length > 0 ? LocalizationService.Text(Strings.ProfileKept_MailFormat, mod) : Strings.ProfileKept_MailNoMod;

    private static string ModName(string mod) => mod.Length > 0 ? mod : Strings.ProfileKept_NoMod;

    private static string Describe(KeptEntry entry) =>
        LocalizationService.Text(Strings.ProfileKept_LineFormat, ModName(entry.Mod), Counts(entry.Skills, entry.Traders, entry.Builds, entry.Items, byMail: false));

    private static string Counts(int skills, int traders, int builds, int items, bool byMail)
    {
        var parts = new List<string>();
        if (skills > 0) parts.Add(Strings.ProfileKept_Skills(skills, skills));
        if (traders > 0) parts.Add(Strings.ProfileItems_Traders(traders, traders));
        if (builds > 0) parts.Add(Strings.ProfileKept_Builds(builds, builds));
        if (items > 0) parts.Add(byMail ? Strings.ProfileKept_ItemsByMail(items, items) : Strings.ProfileItems_Items(items, items));
        return string.Join(Strings.Common_ListSeparator, parts);
    }

    // What went back into each profile, a line per profile opening to each mod.
    private static void ShowReport(IReadOnlyList<(KeptProfile Profile, PutBackResult Result)> done)
    {
        AskWindow.Show(new AskRequest
        {
            Title = Strings.ProfileKept_ReportTitle,
            Lead = Strings.ProfileKept_ReportLead,
            Sections = [AskSection.WithDetails(null, [.. done
                .OrderBy(d => d.Profile.ProfileName, StringComparer.CurrentCultureIgnoreCase)
                .Select(d => new AskLine(
                    LocalizationService.Text(Strings.ProfileClean_ReportLineFormat, d.Profile.ProfileName,
                        Counts(d.Result.Skills, d.Result.Traders, d.Result.Builds, d.Result.Items, byMail: true)),
                    [.. d.Profile.Entries.Select(e => ModName(e.Mod))]))])],
            Detail = [LocalizationService.Text(Strings.ProfileKept_ReportBackupFormat, Strings.Nav_Options, Strings.Profiles_Header)],
            First = Strings.Common_Close,
            Cancel = null,
        });
    }
}
