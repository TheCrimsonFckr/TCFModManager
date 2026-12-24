using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using TCFModManager.App.Localization;
using TCFModManager.App.Services;
using TCFModManager.App.Views;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;

namespace TCFModManager.App.ViewModels;

public sealed record PlayListChoice(Guid? Id, string Name);

// OPEN-92 D2 and Q1: the mod list the picked profile plays with, and the one-time offer to link one.
public partial class PlayViewModel
{
    public ObservableCollection<PlayListChoice> ListChoices { get; } = [];

    [ObservableProperty]
    private PlayListChoice? _selectedListChoice;

    [ObservableProperty]
    private string? _listLinkWarning;

    private bool _settingListChoice;
    private (string? Profile, Guid? List) _warnedFor = (null, null);

    public bool ShowsListLink => !IsRemotePlay && SelectedProfile is not null && ListChoices.Count > 1;

    // The host's playlist for the picked profile, when playing on the Server Map server. Null when the server doesn't send them.
    public string? RemotePlaylist =>
        IsRemotePlay && SelectedProfile is { } item && _remoteRules is { SendsPlaylists: true } rules
            ? rules.PlaylistOf(item.Profile.ProfileId) ?? Strings.Play_PlaysWithNoList
            : null;

    private void RefreshPlaylistLines()
    {
        if (IsRemotePlay)
        {
            foreach (var item in Profiles) item.SetPlaylist(_remoteRules?.PlaylistOf(item.Profile.ProfileId));
            return;
        }

        var links = AppServices.ModLists.GetProfileLinks();
        var lists = PersonalLists();
        foreach (var item in Profiles)
        {
            var link = links.FirstOrDefault(l => string.Equals(l.ProfileId, item.Profile.ProfileId, StringComparison.OrdinalIgnoreCase));
            item.SetPlaylist(link is null ? null : lists.FirstOrDefault(l => l.Id == link.ListId)?.Name);
        }
    }

    private static IReadOnlyList<ModList> PersonalLists() =>
        [.. AppServices.ModLists.GetLists()
            .Where(l => l.Origin != ModListOrigin.Server && !l.IsSnapshot)
            .OrderBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase)];

    private void RefreshListLink()
    {
        List<PlayListChoice> wanted = [new(null, Strings.Play_PlaysWithNoList), .. PersonalLists().Select(l => new PlayListChoice(l.Id, l.Name))];

        var link = SelectedProfile is { } item && !IsRemotePlay ? AppServices.ModLists.GetProfileLink(item.Profile.ProfileId) : null;

        _settingListChoice = true;
        try
        {
            if (!wanted.SequenceEqual(ListChoices))
            {
                ListChoices.Clear();
                foreach (var choice in wanted) ListChoices.Add(choice);
            }

            SelectedListChoice = ListChoices.FirstOrDefault(c => c.Id == link?.ListId) ?? ListChoices[0];
        }
        finally
        {
            _settingListChoice = false;
        }

        RefreshPlaylistLines();
        RefreshListLinkWarning(SelectedProfile?.Profile.ProfileId, link?.ListId);
        OnPropertyChanged(nameof(ShowsListLink));
        OnPropertyChanged(nameof(RemotePlaylist));
    }

    private void RefreshListLinkWarning(string? profileId, Guid? listId)
    {
        if (_warnedFor == (profileId, listId)) return;

        _warnedFor = (profileId, listId);
        ListLinkWarning = listId is not null && ProfileFixActions.StripsOnStartFor(AppServices.SptEnvironment.InstallPath)
            ? Strings.Play_PlaysWithStripWarning
            : null;
    }

    partial void OnSelectedListChoiceChanged(PlayListChoice? value)
    {
        if (_settingListChoice || value is null || IsRemotePlay || SelectedProfile is not { } item) return;

        AppServices.ModLists.LinkProfile(item.Profile.ProfileId, value.Id);
        AppLog.Info("ListProfiles", value.Id is null
            ? $"profile {item.Profile.Username} unlinked"
            : $"profile {item.Profile.Username} plays with \"{value.Name}\"");
        RefreshPlaylistLines();
        RefreshListLinkWarning(item.Profile.ProfileId, value.Id);
    }

    // False when the user cancelled Play.
    private bool OfferListLink(PlayProfileItem item)
    {
        if (IsRemotePlay) return true;

        var id = item.Profile.ProfileId;
        if (AppServices.ModLists.GetProfileLink(id) is not null) return true;
        if (AppServices.ModLists.GetActive() is not { Origin: not ModListOrigin.Server } active) return true;
        if (PersonalLists().Count < 2) return true;

        var settings = new SettingsService().Load();
        if (settings.ProfileLinkOfferOff || settings.ProfileLinkDeclined.Contains(id, StringComparer.OrdinalIgnoreCase)) return true;

        var stop = new AskPick { Text = Strings.Play_LinkOfferDontAsk, IsChecked = false };
        var choice = AskWindow.Show(new AskRequest
        {
            Title = Strings.Play_LinkOfferTitle,
            Lead = Text(Strings.Play_LinkOfferLeadFormat, item.Title, active.Name),
            Picks = new AskPicks(Strings.Play_LinkOfferPickHeading, null, [stop]),
            First = Strings.Play_LinkOfferLink,
            Second = Strings.Play_LinkOfferNoLink,
            Default = AskChoice.First,
        });

        if (choice == AskChoice.Cancel) return false;

        if (choice == AskChoice.First)
        {
            AppServices.ModLists.LinkProfile(id, active.Id);
            AppLog.Info("ListProfiles", $"profile {item.Profile.Username} plays with \"{active.Name}\" (offered at Play)");
            RefreshListLink();
        }

        if (choice == AskChoice.First && !stop.IsChecked) return true;

        var store = new SettingsService();
        settings = store.Load();
        if (choice != AskChoice.First) settings.ProfileLinkDeclined.Add(id);
        if (stop.IsChecked) settings.ProfileLinkOfferOff = true;
        store.Save(settings);

        return true;
    }

    private bool _switchingList;

    // OPEN-92 D3/D6/Q5/Q13/Q14: a linked profile's list, made right before it plays. False when Play stops here.
    private async Task<bool> SwitchToLinkedListAsync(PlayProfileItem item)
    {
        if (IsRemotePlay) return true;
        if (AppServices.ModLists.GetProfileLink(item.Profile.ProfileId) is not { } link) return true;
        if (AppServices.ModLists.Find(link.ListId) is not { } list) return true;

        _switchingList = true;
        try
        {
            PlayStatusIsError = false;
            OfferProfileClean = false;
            if (await AppServices.ModListWorkflow.PreviewAsync(list) is not { } preview) return true;

            var plan = preview.Plan;
            if (plan.IsNoOp)
            {
                if (AppServices.ModLists.GetActiveListId() != list.Id) AppServices.ModLists.SetActive(list.Id);
                return true;
            }

            var counts = Text(Strings.Play_SwitchCountsFormat, plan.Enable.Count(), plan.Disable.Count(), plan.Install.Count() + plan.Update.Count());
            var choice = AskWindow.Show(new AskRequest
            {
                Title = Text(Strings.Play_SwitchTitleFormat, list.Name),
                Lead = Text(plan.RequiresDownloads ? Strings.Play_SwitchLeadReviewFormat : Strings.Play_SwitchLeadFormat, item.Title, list.Name, counts),
                First = Strings.Play_SwitchApply,
                Second = Strings.Play_SwitchPlayAnyway,
                Default = AskChoice.First,
            });

            if (choice == AskChoice.Cancel) return false;

            if (choice == AskChoice.Second)
            {
                AppLog.Info("ListProfiles", $"profile {item.Profile.Username} played without applying \"{list.Name}\"");
                return true;
            }

            if (plan.RequiresDownloads)
            {
                AppLog.Info("ListProfiles", $"profile {item.Profile.Username}: reviewing \"{list.Name}\" before playing");
                AppNavigation.ReviewListThenPlay(list.Id, item.Profile.ProfileId);
                return false;
            }

            return await QuietSwitchAsync(preview, item);
        }
        finally
        {
            _switchingList = false;
        }
    }

    private async Task<bool> QuietSwitchAsync(ModListPreview preview, PlayProfileItem? playing)
    {
        var installPath = preview.Install.InstallPath;
        if (await ListApplyRun.AskAboutProfilesAsync(preview, checking => PlayStatus = checking ? Strings.ProfileItems_Checking : null) is not { } offer)
            return false;

        var held = false;
        if (ModInstallService.RunningBlockers(installPath) is { Count: > 0 } running)
        {
            if (running.Any(NativeServer.Is))
            {
                Fail(ModInstallProblems.InstallInUse(running, ModInstallAction.ApplyList) + " " + Strings.SptLaunch_NativeServer);
                return false;
            }

            if (!ServerUpdateRun.AskForList()) return false;
            if (!await AppServices.ServerRun.HoldForListAsync(installPath))
            {
                if (AppServices.ServerRun.Note is { } note) Fail(note);
                return false;
            }

            held = true;
        }

        ListApplyOutcome outcome;
        try
        {
            outcome = await ListApplyRun.ApplyAsync(preview, offer, PlayStatus ?? string.Empty, m => PlayStatus = m, h => PlayStatus = ModInstallWording.Waiting(h));
        }
        finally
        {
            if (held) AppServices.ServerRun.ReleaseList();
        }

        if (outcome.End != ListApplyEnd.Completed)
        {
            Fail(outcome.Message);
            return false;
        }

        AppLog.Info("ListProfiles", $"applied \"{preview.List.Name}\" for {(playing is null ? "a new profile" : $"profile {playing.Profile.Username}")}");
        PlayStatus = outcome.Message;

        if (held)
        {
            while (AppServices.ServerRun.IsActive)
            {
                PlayStatus = Strings.Play_DirectStartingServer;
                await Task.Delay(500);
            }
        }

        return true;
    }

    // OPEN-92 D4: a list applied from Mod lists picks one of its profiles - the last played, else the first.
    public void PickLinkedProfile(Guid listId)
    {
        if (IsRemotePlay || IsPlaying || _switchingList) return;

        var links = AppServices.ModLists.GetLinkedProfiles(listId);
        if (links.Count == 0) return;

        ProfileLink? LinkOf(PlayProfileItem p) => links.FirstOrDefault(l => string.Equals(l.ProfileId, p.Profile.ProfileId, StringComparison.OrdinalIgnoreCase));

        if (SelectedProfile is { } current && LinkOf(current) is not null) return;

        var linked = Profiles.Where(p => LinkOf(p) is not null).ToList();
        if (linked.Count == 0) return;

        var pick = linked.OrderByDescending(p => LinkOf(p)!.LastPlayedAt ?? DateTimeOffset.MinValue).First();
        AppLog.Info("ListProfiles", $"list applied: Play now starts {pick.Profile.Username}");
        SelectedProfile = pick;
    }

    // OPEN-92 D3: back from Mod lists once the linked list is applied.
    public void PlayAfterApply(string profileId)
    {
        AppNavigation.Navigate(typeof(ProfilePage));
        if (Profiles.FirstOrDefault(p => string.Equals(p.Profile.ProfileId, profileId, StringComparison.OrdinalIgnoreCase)) is { } item) SelectedProfile = item;

        if (SelectedProfile is { } picked && string.Equals(picked.Profile.ProfileId, profileId, StringComparison.OrdinalIgnoreCase) && PlayCommand.CanExecute(null))
            _ = PlayCommand.ExecuteAsync(null);
    }

    // OPEN-92 Q12: a new profile with this list as its playlist - the list applied first, so the profile is made with its mods.
    private Guid? _newProfileList;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NewProfileForNote))]
    private string? _newProfileForName;

    public string? NewProfileForNote => NewProfileForName is { } name ? Text(Strings.Play_NewProfileForListFormat, name) : null;

    public async Task NewProfileForListAsync(Guid listId)
    {
        AppNavigation.Navigate(typeof(ProfilePage));
        if (IsPlaying || _switchingList) return;

        if (IsRemotePlay)
        {
            Fail(Strings.Play_NewProfileForListRemote);
            return;
        }

        if (AppServices.ModLists.Find(listId) is not { } list) return;

        _switchingList = true;
        try
        {
            PlayStatusIsError = false;
            if (await AppServices.ModListWorkflow.PreviewAsync(list) is not { } preview) return;

            if (preview.Plan.RequiresDownloads)
            {
                AppNavigation.ReviewList(list.Id);
                return;
            }

            if (!preview.Plan.IsNoOp)
            {
                if (!await QuietSwitchAsync(preview, null)) return;
            }
            else if (AppServices.ModLists.GetActiveListId() != list.Id)
            {
                AppServices.ModLists.SetActive(list.Id);
            }
        }
        finally
        {
            _switchingList = false;
        }

        await NewProfileAsync();
        if (!ShowNewProfile) return;

        _newProfileList = list.Id;
        NewProfileForName = list.Name;
    }

    partial void OnShowNewProfileChanged(bool value)
    {
        if (value) return;

        _newProfileList = null;
        NewProfileForName = null;
    }

    private void LinkNewProfile(Guid? listId, string username)
    {
        if (listId is not { } id || IsRemotePlay || SelectedProfile is not { } made || made.Profile.Username != username) return;

        AppServices.ModLists.LinkProfile(made.Profile.ProfileId, id);
        AppLog.Info("ListProfiles", $"new profile {username} made for its playlist");
        RefreshListLink();
    }
}
