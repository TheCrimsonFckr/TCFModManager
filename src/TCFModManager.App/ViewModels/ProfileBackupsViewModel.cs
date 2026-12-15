using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TCFModManager.App.Localization;
using TCFModManager.App.Services;
using TCFModManager.App.Views;
using TCFModManager.Core.Services;

namespace TCFModManager.App.ViewModels;

// One act's copies of the SPT profiles on the Options page (OPEN-99 D5), or one older whole-folder copy.
public sealed class ProfileBackupRow(ProfileBackup backup)
{
    public ProfileBackup Backup { get; } = backup;

    public string When => ClockText.DateAndTime(Backup.TakenAt);

    public string Why => ProfileBackupsViewModel.Why(Backup.Reason, Backup.Detail);

    public string Names => string.Join(", ", Backup.Copies.Select(c => c.ProfileName ?? c.ProfileId));

    public string Detail => Backup.IsWholeFolder
        ? LocalizationService.Text(Strings.Profiles_WholeFolderDetailFormat, Backup.Files, DownloadQueueItemViewModel.SizeLabel(Backup.Bytes))
        : LocalizationService.Text(Strings.Profiles_ActDetailFormat, Names, DownloadQueueItemViewModel.SizeLabel(Backup.Bytes));
}

//
// OPEN-12 F4: the copies of the SPT profiles taken before the app changes the install (see Core's
// ProfileBackups) - listed, taken by hand, put back. Lives on the Options page.
//
public sealed partial class ProfileBackupsViewModel : LocalizedViewModel
{
    public ObservableCollection<ProfileBackupRow> Backups { get; } = [];

    public bool IsEmpty => Backups.Count == 0;

    // The line on show; the full explanation is the card's tooltip.
    public string Summary => LocalizationService.Text(Strings.Profiles_SummaryFormat, AppServices.ProfileBackups.Keep);

    public string Description => LocalizationService.Text(Strings.Profiles_DescriptionFormat, AppServices.ProfileBackups.Keep);

    [ObservableProperty]
    private string? _statusMessage;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(BackUpNowCommand), nameof(RestoreCommand))]
    private bool _isBusy;

    private static string? InstallPath =>
        AppServices.SptEnvironment.InstallPath is { Length: > 0 } path ? path : null;

    public static string Reason(string reason) => reason switch
    {
        ProfileBackups.BeforeInstall => Strings.Profiles_ReasonInstall,
        ProfileBackups.BeforeRemove => Strings.Profiles_ReasonRemove,
        ProfileBackups.BeforeList => Strings.Profiles_ReasonList,
        ProfileBackups.BeforeDisable => Strings.Profiles_ReasonDisable,
        ProfileBackups.BeforeRestore => Strings.Profiles_ReasonRestore,
        ProfileBackups.BeforeWipe => Strings.Profiles_ReasonWipe,
        ProfileBackups.BeforeProfileDelete => Strings.Profiles_ReasonProfileDelete,
        ProfileBackups.BeforeClean => Strings.Profiles_ReasonClean,
        ProfileBackups.BeforePutBack => Strings.Profiles_ReasonPutBack,
        ProfileBackups.BeforeSearch => Strings.Profiles_ReasonSearch,
        _ => Strings.Profiles_ReasonManual,
    };

    // With what the act was about, where the caller said (OPEN-99 D2).
    public static string Why(string reason, string? detail)
    {
        var format = reason switch
        {
            ProfileBackups.BeforeInstall => Strings.Profiles_ReasonInstallFormat,
            ProfileBackups.BeforeRemove => Strings.Profiles_ReasonRemoveFormat,
            ProfileBackups.BeforeList => Strings.Profiles_ReasonListFormat,
            ProfileBackups.BeforeDisable => Strings.Profiles_ReasonDisableFormat,
            ProfileBackups.BeforeRestore => Strings.Profiles_ReasonRestoreFormat,
            ProfileBackups.BeforeWipe => Strings.Profiles_ReasonWipeFormat,
            ProfileBackups.BeforeProfileDelete => Strings.Profiles_ReasonProfileDeleteFormat,
            ProfileBackups.BeforeClean => Strings.Profiles_ReasonCleanFormat,
            ProfileBackups.BeforePutBack => Strings.Profiles_ReasonPutBackFormat,
            _ => null,
        };

        return format is null || string.IsNullOrWhiteSpace(detail) ? Reason(reason) : LocalizationService.Text(format, detail);
    }

    // Run each time the Options page opens: every install, removal and list apply can add a copy.
    public void Refresh()
    {
        Backups.Clear();

        if (InstallPath is { } install)
        {
            try
            {
                foreach (var backup in AppServices.ProfileBackups.List(install)) Backups.Add(new ProfileBackupRow(backup));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("Profiles", $"couldn't list the profile backups: {ex.Message}");
            }
        }

        OnPropertyChanged(nameof(IsEmpty));
    }

    // The rows carry text of their own, so a language change rebuilds them.
    protected internal override void RefreshText()
    {
        base.RefreshText();
        Refresh();
    }

    private bool CanChange => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanChange))]
    private async Task BackUpNowAsync()
    {
        if (InstallPath is not { } install)
        {
            StatusMessage = AppMessages.NoSptInstallFolder;
            return;
        }

        IsBusy = true;
        try
        {
            var taken = await Task.Run(() => AppServices.ProfileBackups.BackupNow(install));
            StatusMessage = taken is null ? Strings.Profiles_NoneFound : Strings.Profiles_BackedUp;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            AppLog.Error("Profiles", "backing up by hand failed", ex);
            StatusMessage = LocalizationService.Text(Strings.Profiles_FailedFormat, ex.Message);
        }
        finally
        {
            IsBusy = false;
            Refresh();
        }
    }

    [RelayCommand(CanExecute = nameof(CanChange))]
    private async Task RestoreAsync(ProfileBackupRow? row)
    {
        if (row is null) return;

        if (InstallPath is not { } install)
        {
            StatusMessage = AppMessages.NoSptInstallFolder;
            return;
        }

        if (!await SptInUsePrompt.ClearAsync(install, ModInstallAction.RestoreProfiles)) return;

        if (AskWindow.Show(new AskRequest
            {
                Title = Strings.Profiles_RestoreQuestionTitle,
                Lead = row.Backup.IsWholeFolder
                    ? LocalizationService.Text(Strings.Profiles_RestoreLeadFormat, row.When, row.Why)
                    : LocalizationService.Text(Strings.Profiles_RestoreActLeadFormat, row.Names, row.When, row.Why),
                Detail = [row.Backup.IsWholeFolder ? Strings.Profiles_RestoreDetail : Strings.Profiles_RestoreActDetail],
                First = Strings.Profiles_Restore,
            }) != AskChoice.First) return;

        IsBusy = true;
        try
        {
            await Task.Run(() => AppServices.ProfileBackups.Restore(row.Backup, install));
            StatusMessage = LocalizationService.Text(Strings.Profiles_RestoredFormat, row.When);
        }
        catch (ModInstallException ex)
        {
            StatusMessage = ModInstallProblems.Describe(ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            AppLog.Error("Profiles", "putting a profile backup back failed", ex);
            StatusMessage = LocalizationService.Text(Strings.Profiles_FailedFormat, ex.Message);
        }
        finally
        {
            IsBusy = false;
            Refresh();
        }
    }

    [RelayCommand]
    private void OpenFolder()
    {
        if (InstallPath is not { } install) return;

        var folder = AppServices.ProfileBackups.FolderFor(install);
        try
        {
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLog.Warn("Profiles", $"couldn't open {folder}: {ex.Message}");
            StatusMessage = Strings.Common_FolderOpenFailed;
        }
    }
}
