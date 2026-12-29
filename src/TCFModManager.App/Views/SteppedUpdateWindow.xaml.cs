using System.Net.Http;
using System.Windows;
using TCFModManager.App.Behaviors;
using TCFModManager.App.Localization;
using TCFModManager.App.Services;
using TCFModManager.App.ViewModels;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using TCFModManager.Core.SpModApi;
using Wpf.Ui.Controls;

namespace TCFModManager.App.Views;

//
// OPEN-102 S9: shown before anything else, on data only an older build can carry over (see SteppedUpdate).
// Puts that build in over this one with the usual updater. Nothing here may touch AppServices.
//
public partial class SteppedUpdateWindow : FluentWindow
{
    private static string Text(string format, params object?[] values) => LocalizationService.Text(format, values);

    private static string StepVersion => $"v{SteppedUpdate.Version}";

    private readonly CancellationTokenSource _closed = new();
    private bool _startsAnyway;

    private SteppedUpdateWindow()
    {
        InitializeComponent();
        WindowScaling.Attach(this);
        DialogFit.Attach(this);

        LeadText.Text = Text(Strings.SteppedUpdate_LeadFormat, StepVersion);
        GetButton.Content = Text(Strings.SteppedUpdate_GetFormat, StepVersion);
        FirstStepText.Text = Text(Strings.SteppedUpdate_FirstFormat, GetButton.Content);
        SecondStepText.Text = Text(Strings.SteppedUpdate_SecondFormat, Strings.Nav_AppUpdate);

        if (string.Equals(AppUpdateInstaller.PendingVersion, SteppedUpdate.Version, StringComparison.OrdinalIgnoreCase))
        {
            Failed(AppUpdateProblems.Describe(new AppUpdateException(AppUpdateFailure.NotFinished)
            {
                Version = SteppedUpdate.Version,
                Folder = AppUpdateInstaller.PayloadDirectory,
            }));
        }

        Closed += (_, _) => _closed.Cancel();
    }

    // False when the app should close: the older build is about to take over, or the user chose to stop here.
    public static bool StartsAnyway()
    {
        AppLog.Info("AppUpdate", $"the data is from before v1.32.0-beta: asking to go through {SteppedUpdate.Version} first");
        var window = new SteppedUpdateWindow();
        window.ShowDialog();
        return window._startsAnyway;
    }

    private async void GetButton_Click(object sender, RoutedEventArgs e)
    {
        if (!ReadModPageConfirmationWindow.Confirm(SelfMod.Name, SelfMod.ModPageUrl, allowSkip: false)) return;

        Working(true);
        try
        {
            await PutInAsync(_closed.Token);
            Close();
        }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested)
        {
            AppUpdateInstaller.ClearWorkingFiles();
        }
        catch (Exception ex)
        {
            AppLog.Error("AppUpdate", $"{SteppedUpdate.Version} couldn't be put in", ex);
            Working(false);
            Failed(Describe(ex));
        }
    }

    private async Task PutInAsync(CancellationToken ct)
    {
        Say(Text(Strings.AppUpdate_DownloadingFormat, StepVersion));

        var spMod = new SpModApiClient(traffic: new SpModTraffic(usage: SpModUsageViewModel.OnThisPc()));
        AppUpdateInfo? update;
        try
        {
            update = await new AppUpdateService(spMod).FindAsync(SteppedUpdate.Version, ct);
        }
        finally
        {
            spMod.Traffic.Usage.Save();
        }

        if (update is null) throw new AppUpdateException(AppUpdateFailure.NoDownloadFile) { Version = SteppedUpdate.Version };

        var progress = new Progress<double>(fraction =>
        {
            Progress.Value = fraction;
            Say(fraction < 0.85
                ? Text(Strings.AppUpdate_DownloadingProgressFormat, StepVersion, fraction / 0.85)
                : Strings.AppUpdate_Unpacking);
        });
        var retrying = new Progress<DownloadRetry>(retry =>
            Say(DownloadProblems.Waiting(retry) ?? Text(Strings.AppUpdate_DownloadingFormat, StepVersion)));

        using var downloads = new ModDownloadService();
        await new AppUpdateInstaller(downloads).PrepareAsync(update, progress, ct, retrying);
        ct.ThrowIfCancellationRequested();

        Say(Strings.AppUpdate_Restarting);
        if (WineHost.IsWine)
        {
            AppUpdateInstaller.ApplyInProcess(SteppedUpdate.Version);
            AppUpdateInstaller.StartUpdatedApp();
        }
        else
        {
            await AppUpdateInstaller.LaunchApplyScriptAsync(SteppedUpdate.Version);
        }
    }

    private static string Describe(Exception ex) => ex switch
    {
        SpModApiRateLimitedException { Until: { } until } => Text(Strings.Api_PausedUntilFormat, ApiProblems.Clock(until)),
        SpModApiException => ApiProblems.Describe(ex),
        AppUpdateException problem => AppUpdateProblems.Describe(problem),
        DownloadHttpException => AppUpdateProblems.Unexpected(ex),
        HttpRequestException => Text(Strings.AppUpdate_UnreachableFormat, ex.Message),
        OperationCanceledException => Strings.AppUpdate_TimedOut,
        _ => AppUpdateProblems.Unexpected(ex),
    };

    private void Say(string status) => StatusText.Text = status;

    private void Working(bool working)
    {
        GetButton.IsEnabled = !working;
        WithoutButton.IsEnabled = !working;
        ProgressPanel.Visibility = working ? Visibility.Visible : Visibility.Collapsed;
        Progress.Value = 0;
        if (working) FailedBar.Visibility = Visibility.Collapsed;
    }

    private void Failed(string message)
    {
        FailedBar.Message = message;
        FailedBar.Visibility = Visibility.Visible;
        WithoutText.Visibility = Visibility.Visible;
        WithoutButton.Visibility = Visibility.Visible;
    }

    private void WithoutButton_Click(object sender, RoutedEventArgs e)
    {
        AppLog.Warn("AppUpdate", "starting without the older build's data; its files stay where they are");
        _startsAnyway = true;
        Close();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
