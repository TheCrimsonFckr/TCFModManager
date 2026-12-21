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

    public bool ShowsListLink => IsDirectLaunchOn && !IsRemotePlay && SelectedProfile is not null && ListChoices.Count > 1;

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

        RefreshListLinkWarning(SelectedProfile?.Profile.ProfileId, link?.ListId);
        OnPropertyChanged(nameof(ShowsListLink));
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
        else
        {
            settings.ProfileLinkDeclined.Add(id);
        }

        if (stop.IsChecked) settings.ProfileLinkOfferOff = true;
        if (choice != AskChoice.First || stop.IsChecked) new SettingsService().Save(settings);

        return true;
    }
}
