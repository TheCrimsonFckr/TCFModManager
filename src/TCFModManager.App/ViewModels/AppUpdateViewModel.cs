using System.Collections.ObjectModel;
using System.Net.Http;
using System.Windows;
using System.Windows.Interop;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using TCFModManager.App.Localization;
using TCFModManager.App.Services;
using TCFModManager.App.Views;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using TCFModManager.Core.SpModApi;

using Wpf.Ui.Controls;

namespace TCFModManager.App.ViewModels;

//
// App-lifetime state for "is there a newer version of this app on sp-mod.com, and does the user
// want it". Backs both the banner in MainWindow and the App update page.
//
// The whole feature runs through sp-mod.com's public API and sp-mod.com's own download link for
// this app's listing - the same file, from the same place, as clicking Download on the mod page.
// It doesn't bypass the mod page either: the existing ReadModPageConfirmationWindow gate applies
// here exactly as it does to installing any other mod, so the page is always opened first.
//
public partial class AppUpdateViewModel : LocalizedViewModel
{
    private static string Text(string format, params object?[] values) =>
        LocalizationService.Text(format, values);

    private readonly AppUpdateService _updates = new(AppServices.SpModApi);
    private readonly AppUpdateInstaller _installer = new(AppServices.Downloads);
    private readonly SettingsService _settings = new();

    private CancellationTokenSource? _installCts;

    public string CurrentVersion => AppVersion.Current;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateAvailable))]
    [NotifyPropertyChangedFor(nameof(ShowUpdateBadge))]
    [NotifyPropertyChangedFor(nameof(ShowUpToDate))]
    [NotifyPropertyChangedFor(nameof(LatestVersion))]
    [NotifyPropertyChangedFor(nameof(Changelog))]
    [NotifyPropertyChangedFor(nameof(ChangeTitle))]
    [NotifyPropertyChangedFor(nameof(ChangeSummary))]
    [NotifyPropertyChangedFor(nameof(BannerTitle))]
    [NotifyPropertyChangedFor(nameof(BannerSeverity))]
    [NotifyPropertyChangedFor(nameof(BadgeSeverity))]
    [NotifyPropertyChangedFor(nameof(DownloadSizeText))]
    [NotifyPropertyChangedFor(nameof(PublishedText))]
    [NotifyCanExecuteChangedFor(nameof(InstallUpdateCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenModPageCommand))]
    private AppUpdateInfo? _update;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckForUpdatesCommand))]
    private bool _isChecking;

    // True once a check has run, so the page can tell "not checked yet" apart from "nothing new".
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowUpToDate))]
    private bool _hasChecked;

    // Why the last check couldn't complete. Null when it did.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowUpToDate))]
    private string? _checkError;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallUpdateCommand))]
    [NotifyCanExecuteChangedFor(nameof(CheckForUpdatesCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelInstallCommand))]
    private bool _isInstalling;

    [ObservableProperty]
    private double _installProgress;

    [ObservableProperty]
    private string? _installStatus;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanReportInstallFailure))]
    [NotifyCanExecuteChangedFor(nameof(ReportInstallFailureCommand))]
    private string? _installError;

    private Exception? _installFailure;

    // ---- An update that didn't go in before the app restarted (OPEN-103 S13) ---------------------

    private UnfinishedAppUpdate? _unfinished;

    public bool HasUnfinished => _unfinished is not null;

    public string? UnfinishedMessage => _unfinished is { } unfinished ? AppUpdateProblems.Describe(unfinished.Problem) : null;

    [ObservableProperty]
    private bool _isUnfinishedBarOpen;

    [RelayCommand]
    private void ReportUnfinished()
    {
        if (_unfinished is { } unfinished)
            ReportProblemWindow.Open(ProblemFacts.Context(ProblemSource.AppUpdate, unfinished.Problem, UnfinishedMessage));
    }

    private void SetUnfinished(UnfinishedAppUpdate? unfinished)
    {
        _unfinished = unfinished;
        IsUnfinishedBarOpen = unfinished is { IsNew: true };
        OnPropertyChanged(nameof(HasUnfinished));
        OnPropertyChanged(nameof(UnfinishedMessage));
    }

    public bool CanReportInstallFailure => _installFailure is not null && InstallError is not null;

    // Drives the banner in MainWindow. Two-way bound to the InfoBar, so the user closing it is a
    // dismissal - see OnIsBannerOpenChanged.
    [ObservableProperty]
    private bool _isBannerOpen;

    public bool UpdateAvailable => Update?.IsUpdate == true;

    // Deliberately requires a completed, successful check: a page that hasn't looked yet, or whose
    // look failed, must not claim the app is up to date.
    public bool ShowUpToDate => HasChecked && CheckError is null && !UpdateAvailable;

    public string? LatestVersion => Update?.LatestVersion;

    public string? Changelog => Update?.Changelog;

    // ---- Version history (OPEN-79) -------------------------------------------------------------

    public ObservableCollection<AppReleaseRowViewModel> Releases { get; } = [];

    public bool HasReleases => Releases.Count > 0;

    private const int ReleasesShown = 5;

    partial void OnUpdateChanged(AppUpdateInfo? value) => ShowReleases(value?.Releases ?? []);

    private void ShowReleases(IReadOnlyList<AppRelease> releases)
    {
        var open = Releases.Where(r => r.IsExpanded).Select(r => r.Version).ToHashSet(StringComparer.OrdinalIgnoreCase);

        Releases.Clear();
        foreach (var release in releases.Take(ReleasesShown))
            Releases.Add(new AppReleaseRowViewModel(release, IsRunning(release.Version)) { IsExpanded = open.Contains(release.Version) });

        OnPropertyChanged(nameof(HasReleases));
    }

    private static bool IsRunning(string version) =>
        SemanticVersion.TryParse(version, out var listed) && SemanticVersion.TryParse(AppVersion.Current, out var running)
            ? listed == running
            : string.Equals(version, AppVersion.Current, StringComparison.OrdinalIgnoreCase);

    // ---- What kind of update this is ----------------------------------------------------------
    //
    // Which of the three numbers moved is the most useful thing to tell someone deciding whether to
    // update now or later, so it's stated plainly rather than left for them to infer from the
    // version string.

    public string ChangeTitle => Update?.IsRequired == true ? Strings.AppUpdate_ChangeRequired : Update?.ChangeKind switch
    {
        VersionChangeKind.Patch => Strings.AppUpdate_ChangePatch,
        VersionChangeKind.Minor => Strings.AppUpdate_ChangeMinor,
        VersionChangeKind.Major => Strings.AppUpdate_ChangeMajor,
        _ => Strings.AppUpdate_ChangeUnknown,
    };

    public string ChangeSummary => Update is null
        ? string.Empty
        : Update.IsRequired ? Text(Strings.AppUpdate_RequiredBodyFormat, Update.LatestVersion)
        : Update.ChangeKind switch
        {
            VersionChangeKind.Patch =>
                Text(Strings.AppUpdate_PatchBodyFormat, Update.LatestVersion),

            VersionChangeKind.Minor =>
                Text(Strings.AppUpdate_MinorBodyFormat, Update.LatestVersion),

            VersionChangeKind.Major =>
                Text(Strings.AppUpdate_MajorBodyFormat, Update.LatestVersion),

            _ =>
                Text(
                    Strings.AppUpdate_UnknownBodyFormat,
                    Update.LatestVersion,
                    Update.CurrentVersion),
        };

    public InfoBarSeverity BannerSeverity => Update?.IsRequired == true ? InfoBarSeverity.Warning : Update?.ChangeKind switch
    {
        VersionChangeKind.Minor => InfoBarSeverity.Success,
        VersionChangeKind.Major => InfoBarSeverity.Warning,
        _ => InfoBarSeverity.Informational,
    };

    public InfoBadgeSeverity BadgeSeverity => !UpdateAvailable && AddonPartsDiffer
        ? InfoBadgeSeverity.Caution
        : Update?.ChangeKind switch
        {
            VersionChangeKind.Minor => InfoBadgeSeverity.Success,
            VersionChangeKind.Major => InfoBadgeSeverity.Attention,
            _ => InfoBadgeSeverity.Informational,
        };

    public string BannerTitle => Text(Strings.AppUpdate_BannerTitleFormat, ChangeTitle, LatestVersion);

    public string? DownloadSizeText => Update?.DownloadSizeBytes is > 0
        ? Text(Strings.AppUpdate_DownloadSizeFormat, Update.DownloadSizeBytes.Value / (1024d * 1024d))
        : null;

    public string? PublishedText => Update?.PublishedAt is { } published
        ? Text(Strings.AppUpdate_PublishedFormat, published.ToLocalTime())
        : null;

    // ---- Checking ------------------------------------------------------------------------------

    //
    // The check MainWindow fires once on launch. Anything that goes wrong is logged and shown on
    // the update page rather than interrupting startup - not being able to reach sp-mod.com is not
    // a reason to put a dialog in front of someone who just opened the app.
    //
    public async Task CheckOnStartupAsync()
    {
        SetUnfinished(AppUpdateInstaller.Unfinished);

        // Lets the catalog fetch get its first requests away before adding two more. sp-mod.com
        // rate limits at the edge, and the catalog is what the user is actually waiting to see.
        await Task.Delay(TimeSpan.FromSeconds(3)).ConfigureAwait(true);

        await RunCheckAsync(announce: true).ConfigureAwait(true);
        _ = AskForRequiredUpdateAsync();
    }

    // ---- A required update (OPEN-102 S7) ---------------------------------------------------------

    private async Task AskForRequiredUpdateAsync()
    {
        try
        {
            var failed = UnfinishedMessage;

            while (Update is { IsRequired: true, CanInstall: true } && await WhenItCanBeAskedAsync())
            {
                if (Update is not { IsRequired: true, CanInstall: true } update) return;

                var choice = AskWindow.Show(new AskRequest
                {
                    Title = Strings.AppUpdate_RequiredTitle,
                    Warning = failed,
                    Lead = Text(Strings.AppUpdate_RequiredLeadFormat, CurrentVersion, update.LatestVersion),
                    Detail = [Strings.AppUpdate_InstallNote],
                    Footnote = failed is null ? null : Strings.AppUpdate_RequiredLaterNote,
                    First = Strings.AppUpdate_RequiredNow,
                    Second = failed is null ? null : Strings.AppUpdate_RequiredLater,
                    Cancel = Strings.AppUpdate_RequiredCloseApp,
                });

                if (choice == AskChoice.Second)
                {
                    AppLog.Warn("AppUpdate", $"{update.LatestVersion} is required but didn't go in: the user carried on with {CurrentVersion}");
                    return;
                }

                if (choice == AskChoice.Cancel)
                {
                    AppLog.Info("AppUpdate", $"{update.LatestVersion} is required: the user chose to close the app");
                    AppTray.Quit();
                    continue;
                }

                AppLog.Info("AppUpdate", $"{update.LatestVersion} is required: the user chose to update");
                AppNavigation.Navigate(typeof(AppUpdatePage));
                await InstallUpdateCommand.ExecuteAsync(null);
                if (_installFailure is not null) failed = InstallError;
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("AppUpdate", "asking for a required update failed", ex);
        }
    }

    // Once the window is on screen with nothing else open over it. False when the app is closing.
    private async Task<bool> WhenItCanBeAskedAsync()
    {
        var starting = System.Diagnostics.Stopwatch.StartNew();

        while (!AppTray.IsQuitting && !InstallExit.IsFinishing)
        {
            if (Application.Current?.MainWindow is { IsVisible: true } window
                && window.WindowState != WindowState.Minimized
                && (!AppServices.Startup.IsStarting || starting.Elapsed > TimeSpan.FromSeconds(90))
                && !ComponentDispatcher.IsThreadModal
                && !IsInstalling
                && !IsChecking)
            {
                return true;
            }

            await Task.Delay(500).ConfigureAwait(true);
        }

        return false;
    }

    private bool CanCheckForUpdates() => !IsChecking && !IsInstalling;

    [RelayCommand(CanExecute = nameof(CanCheckForUpdates))]
    private Task CheckForUpdatesAsync() => RunCheckAsync(announce: false);

    //
    // <param name="announce">Whether a found update should raise the banner. True for the automatic
    // startup check; false for the user pressing "Check now", who is already looking at the page and
    // doesn't need a banner over the top of it.</param>
    //
    private async Task RunCheckAsync(bool announce)
    {
        IsChecking = true;
        CheckError = null;

        try
        {
            Update = await (announce ? SpModTraffic.AutomaticAsync(() => _updates.CheckAsync()) : SpModTraffic.AskAnywayAsync(() => _updates.CheckAsync())).ConfigureAwait(true);
            HasChecked = true;

            // A version the user has already closed the banner on stays closed until something
            // newer than it is published. A required one always shows.
            var dismissed = _settings.Load().DismissedAppUpdateVersion;
            if (UpdateAvailable && announce && !IsUnfinishedBarOpen
                && (Update!.IsRequired || !string.Equals(dismissed, Update.LatestVersion, StringComparison.OrdinalIgnoreCase)))
                IsBannerOpen = true;
        }
        catch (SpModApiException ex)
        {
            CheckError = ApiProblems.Describe(ex);
        }
        catch (HttpRequestException ex)
        {
            CheckError = Text(Strings.AppUpdate_UnreachableFormat, ex.Message);
        }
        catch (OperationCanceledException)
        {
            // HttpClient surfaces a request timeout as this rather than HttpRequestException.
            CheckError = Strings.AppUpdate_TimedOut;
        }
        catch (Exception ex)
        {
            CheckError = Text(Strings.AppUpdate_CheckUnexpectedFormat, ex.Message);
            AppLog.Error("AppUpdate", "update check failed", ex);
        }
        finally
        {
            IsChecking = false;
            if (CheckError is not null) AppLog.Warn("AppUpdate", CheckError);
        }

        RefreshServerMapInstall();
    }

    // ---- Acting on it ---------------------------------------------------------------------------

    private bool CanOpenModPage() => !string.IsNullOrWhiteSpace(Update?.ModPageUrl);

    [RelayCommand(CanExecute = nameof(CanOpenModPage))]
    private void OpenModPage()
    {
        if (Update?.ModPageUrl is not { } url) return;

        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
    }

    private bool CanInstallUpdate() => Update?.CanInstall == true && !IsInstalling;

    [RelayCommand(CanExecute = nameof(CanInstallUpdate))]
    private async Task InstallUpdateAsync()
    {
        if (Update is not { CanInstall: true } update) return;

        // The same gate every other install in this app goes through, for the same reason: the
        // mod page gets opened first, so nothing is downloaded without the author's page - and
        // whatever they've written on it - having been in front of the user.
        //
        // allowSkip: false because this one ignores the "skip mod pages" option. Skipping a mod's
        // page costs you its install notes; skipping this app's page costs you the release notes
        // for the build about to replace the one you are running.
        if (!ReadModPageConfirmationWindow.Confirm(SelfMod.Name, update.ModPageUrl, allowSkip: false))
        {
            AppLog.Info("AppUpdate", "update cancelled at the mod page gate");
            return;
        }

        _installCts?.Dispose();
        _installCts = new CancellationTokenSource();

        IsInstalling = true;
        _installFailure = null;
        InstallError = null;
        InstallProgress = 0;
        InstallStatus = Text(Strings.AppUpdate_DownloadingFormat, update.LatestVersion);

        try
        {
            var progress = new Progress<double>(fraction =>
            {
                InstallProgress = fraction * 100;
                InstallStatus = fraction < 0.85
                    ? Text(
                        Strings.AppUpdate_DownloadingProgressFormat,
                        update.LatestVersion,
                        fraction / 0.85)
                    : Strings.AppUpdate_Unpacking;
            });

            var retrying = new Progress<DownloadRetry>(retry =>
                InstallStatus = DownloadProblems.Waiting(retry) ?? Text(Strings.AppUpdate_DownloadingFormat, update.LatestVersion));

            SetUnfinished(null);
            await _installer.PrepareAsync(update, progress, _installCts.Token, retrying).ConfigureAwait(true);

            await InstallExit.FinishAsync(waiting => InstallStatus = waiting, _installCts.Token);
            if (!AppServices.BrokenModFinder.MayClose()) throw new OperationCanceledException();

            InstallStatus = Strings.AppUpdate_Restarting;
            if (WineHost.IsWine)
            {
                AppUpdateInstaller.ApplyInProcess(update.LatestVersion);
                AppUpdateInstaller.StartUpdatedApp();
            }
            else
            {
                await AppUpdateInstaller.LaunchApplyScriptAsync(update.LatestVersion).ConfigureAwait(true);
            }

            // The script is already waiting on this process. Shutdown (rather than Environment.Exit)
            // so App.OnExit still runs and the log is flushed before the swap happens. Through the
            // tray's End, so the window closing isn't taken for a close to the tray.
            AppTray.End();
        }
        catch (OperationCanceledException)
        {
            AppUpdateInstaller.ClearWorkingFiles();
            InstallStatus = null;
            _installFailure = null;
            InstallError = Strings.AppUpdate_Cancelled;
        }
        catch (AppUpdateException ex)
        {
            if (ex.Reason is not (AppUpdateFailure.SwapFailed or AppUpdateFailure.UpdaterWouldNotStart))
                AppUpdateInstaller.ClearWorkingFiles();
            InstallStatus = null;
            _installFailure = ex;
            InstallError = AppUpdateProblems.Describe(ex);

            // The reason and the sentence both go in: the reason is what a log is searched for, the
            // sentence carries the numbers behind it.
            AppLog.Error("AppUpdate", $"update could not be applied ({ex.Reason}): {InstallError}", ex);
        }
        catch (Exception ex)
        {
            AppUpdateInstaller.ClearWorkingFiles();
            InstallStatus = null;
            _installFailure = ex;
            InstallError = AppUpdateProblems.Unexpected(ex);
            AppLog.Error("AppUpdate", "update failed", ex);
        }
        finally
        {
            IsInstalling = false;
            if (!AppTray.IsQuitting && !InstallExit.IsFinishing) InstallGate.Open();
        }
    }

    [RelayCommand(CanExecute = nameof(CanReportInstallFailure))]
    private void ReportInstallFailure() =>
        ReportProblemWindow.Open(ProblemFacts.Context(ProblemSource.AppUpdate, _installFailure, InstallError));

    private bool CanCancelInstall() => IsInstalling;

    [RelayCommand(CanExecute = nameof(CanCancelInstall))]
    private void CancelInstall() => _installCts?.Cancel();

    // Closing the banner is how a release gets skipped. Persisted, so a bug-fix update someone has
    // decided against doesn't reappear on every launch - anything published after it still will.
    partial void OnIsBannerOpenChanged(bool value)
    {
        if (value || Update?.LatestVersion is not { } version) return;

        var settings = _settings.Load();
        if (string.Equals(settings.DismissedAppUpdateVersion, version, StringComparison.OrdinalIgnoreCase)) return;

        settings.DismissedAppUpdateVersion = version;
        _settings.Save(settings);
        AppLog.Info("AppUpdate", $"banner dismissed for {version}");
    }
}
