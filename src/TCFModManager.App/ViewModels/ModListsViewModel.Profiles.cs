using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TCFModManager.App.Localization;
using TCFModManager.App.Services;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;

namespace TCFModManager.App.ViewModels;

// OPEN-92 D2/Q7/Q12: the profiles a list is the playlist of, and a new profile made with it.
public partial class ModListsViewModel
{
    [ObservableProperty]
    private string? _listProfilesLine;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NewProfileForListCommand))]
    private bool _canMakeProfileForList;

    private Guid? _newProfileAfterApply;

    private void RefreshListProfiles()
    {
        if (Selected is not { List: { Origin: not ModListOrigin.Server } list })
        {
            ListProfilesLine = null;
            CanMakeProfileForList = false;
            return;
        }

        var directLaunch = new SettingsService().Load().DirectLaunch;
        CanMakeProfileForList = directLaunch;

        var links = AppServices.ModLists.GetLinkedProfiles(list.Id);
        List<string> names = links.Count == 0
            ? []
            : SptLocalProfiles.Read(AppServices.SptEnvironment.InstallPath)
                .Where(p => links.Any(l => string.Equals(l.ProfileId, p.ProfileId, StringComparison.OrdinalIgnoreCase)))
                .Select(p => new PlayProfileItem(p).Title)
                .ToList();

        ListProfilesLine = names.Count > 0
            ? Text(Strings.ModLists_PlaylistProfilesFormat, TextLists.Join(names))
            : directLaunch ? Strings.ModLists_NoPlaylistProfiles : null;
    }

    [RelayCommand(CanExecute = nameof(CanMakeProfileForList))]
    private async Task NewProfileForListAsync()
    {
        if (Selected is not { List: { Origin: not ModListOrigin.Server } list }) return;

        var planned = await _service.PreviewAsync(list);
        if (planned is { Plan.RequiresDownloads: true })
        {
            _newProfileAfterApply = list.Id;
            if (PreviewCommand.CanExecute(null)) await PreviewCommand.ExecuteAsync(null);
            StatusMessage = Strings.ModLists_NewProfileApplyFirst;
            return;
        }

        await AppServices.Play.NewProfileForListAsync(list.Id);
    }

    private bool TakeNewProfileAfterApply(Guid listId)
    {
        if (_newProfileAfterApply != listId) return false;

        _newProfileAfterApply = null;
        return true;
    }
}
