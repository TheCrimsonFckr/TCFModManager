using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TCFModManager.App.Localization;
using TCFModManager.App.Services;
using TCFModManager.App.Views;
using TCFModManager.Core.Services;

namespace TCFModManager.App.ViewModels;

// One copy of the picked profile on the Profile page's Backups card.
public sealed class ProfileCopyRow(ProfileCopy copy)
{
    public ProfileCopy Copy { get; } = copy;

    public string When => ClockText.DateAndTime(Copy.TakenAt);

    public string Why => ProfileBackupsViewModel.Why(Copy.Reason, Copy.Detail);

    public string Detail => Copy.InWholeFolder
        ? LocalizationService.Text(Strings.ProfileBackups_WholeFolderFormat, DownloadQueueItemViewModel.SizeLabel(Copy.Bytes))
        : DownloadQueueItemViewModel.SizeLabel(Copy.Bytes);
}

//
// OPEN-99 D4: the picked profile's backups on the Profile page - newest first, each put back on its
// own, and one taken by hand. Not for a profile on a connected server: its files are on that machine.
//
public partial class PlayViewModel
{
    private const int CopiesShown = 5;

    private IReadOnlyList<ProfileCopy> _allCopies = [];
    private int _copiesRead;

    public ObservableCollection<ProfileCopyRow> ProfileCopies { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowAllCopiesText))]
    private bool _showAllCopies;

    [ObservableProperty]
    private string? _copiesStatus;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(BackUpProfileNowCommand), nameof(RestoreProfileCopyCommand))]
    private bool _copiesBusy;

    public bool HasBackupsCard => !IsRemotePlay && SelectedProfile is not null && LocalInstall is not null;

    public bool HasNoCopies => _allCopies.Count == 0;

    public bool HasMoreCopies => _allCopies.Count > CopiesShown;

    public string BackupsHint => LocalizationService.Text(Strings.ProfileBackups_HintFormat, AppServices.ProfileBackups.Keep);

    public string ShowAllCopiesText => ShowAllCopies
        ? Strings.ProfileBackups_ShowFewer
        : LocalizationService.Text(Strings.ProfileBackups_ShowAllFormat, _allCopies.Count);

    private static string? LocalInstall => AppServices.SptEnvironment.InstallPath is { Length: > 0 } path ? path : null;

    partial void OnShowAllCopiesChanged(bool value) => ShowCopies();

    // On opening the Profile page, on picking a profile, and after the card's own changes.
    public async Task RefreshCopiesAsync()
    {
        var read = ++_copiesRead;
        var install = LocalInstall;
        var id = IsRemotePlay ? null : SelectedProfile?.Profile.ProfileId;

        IReadOnlyList<ProfileCopy> copies = [];
        if (install is not null && id is not null)
        {
            try
            {
                copies = await Task.Run(() => AppServices.ProfileBackups.CopiesOf(install, id));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("Profiles", $"couldn't list the backups of {id}: {ex.Message}");
            }
        }

        if (read != _copiesRead) return;

        _allCopies = copies;
        ShowCopies();
    }

    private void ResetCopies()
    {
        CopiesStatus = null;
        ShowAllCopies = false;
        _ = RefreshCopiesAsync();
    }

    private void ShowCopies()
    {
        ProfileCopies.Clear();
        foreach (var copy in ShowAllCopies ? _allCopies : _allCopies.Take(CopiesShown)) ProfileCopies.Add(new ProfileCopyRow(copy));

        OnPropertyChanged(nameof(HasBackupsCard));
        OnPropertyChanged(nameof(HasNoCopies));
        OnPropertyChanged(nameof(HasMoreCopies));
        OnPropertyChanged(nameof(ShowAllCopiesText));
        OnPropertyChanged(nameof(BackupsHint));
    }

    [RelayCommand]
    private void ToggleShowAllCopies() => ShowAllCopies = !ShowAllCopies;

    private bool CanChangeCopies => !CopiesBusy;

    [RelayCommand(CanExecute = nameof(CanChangeCopies))]
    private async Task BackUpProfileNowAsync()
    {
        if (LocalInstall is not { } install || SelectedProfile is not { } item) return;

        CopiesBusy = true;
        try
        {
            var taken = await Task.Run(() => AppServices.ProfileBackups.BackupNow(install, item.Profile.ProfileId));
            CopiesStatus = taken is null ? Strings.ProfileBackups_NotOnDisk : Strings.ProfileBackups_BackedUp;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            AppLog.Error("Profiles", $"backing up {item.Profile.ProfileId} by hand failed", ex);
            CopiesStatus = LocalizationService.Text(Strings.Profiles_FailedFormat, ex.Message);
        }
        finally
        {
            CopiesBusy = false;
            await RefreshCopiesAsync();
        }
    }

    [RelayCommand(CanExecute = nameof(CanChangeCopies))]
    private async Task RestoreProfileCopyAsync(ProfileCopyRow? row)
    {
        if (row is null || LocalInstall is not { } install || SelectedProfile is not { } item) return;

        if (!await SptInUsePrompt.ClearAsync(install, ModInstallAction.RestoreProfiles)) return;

        if (AskWindow.Show(new AskRequest
            {
                Title = Strings.ProfileBackups_RestoreTitle,
                Lead = LocalizationService.Text(Strings.ProfileBackups_RestoreLeadFormat, item.Title, row.When, row.Why),
                Detail = [Strings.ProfileBackups_RestoreDetail],
                First = Strings.Profiles_Restore,
            }) != AskChoice.First) return;

        CopiesBusy = true;
        try
        {
            await Task.Run(() => AppServices.ProfileBackups.RestoreProfile(row.Copy, install));
            CopiesStatus = LocalizationService.Text(Strings.ProfileBackups_RestoredFormat, item.Title, row.When);
        }
        catch (ModInstallException ex)
        {
            CopiesStatus = ModInstallProblems.Describe(ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            AppLog.Error("Profiles", $"putting back a backup of {item.Profile.ProfileId} failed", ex);
            CopiesStatus = LocalizationService.Text(Strings.Profiles_FailedFormat, ex.Message);
        }
        finally
        {
            CopiesBusy = false;
            await RefreshCopiesAsync();
            RefreshStats(install);
        }
    }
}
