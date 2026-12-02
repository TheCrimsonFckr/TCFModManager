using CommunityToolkit.Mvvm.ComponentModel;
using TCFModManager.App.Localization;
using TCFModManager.App.Services;
using TCFModManager.Core.Services;

namespace TCFModManager.App.ViewModels;

//
// OPEN-81 Q8: starting SPT from the app waits while keeping up with the server is downloading and
// installing. A run left only waiting for SPT to close is not waited for.
//
public partial class PlayViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartServer))]
    [NotifyPropertyChangedFor(nameof(CanStartClient))]
    [NotifyPropertyChangedFor(nameof(CanStartHeadless))]
    [NotifyPropertyChangedFor(nameof(CanQuickPlay))]
    private bool _isWaitingForKeepUp;

    private static bool KeepUpBusy =>
        AppServices.ServerAutoUpdate is { IsRunning: true, IsOnlyWaitingForSpt: false };

    // False when another start is already waiting, so a second press does nothing.
    private async Task<bool> WaitForKeepUpAsync(Action<string> show, CancellationToken ct = default)
    {
        if (IsWaitingForKeepUp) return false;
        if (!KeepUpBusy) return true;

        IsWaitingForKeepUp = true;

        try
        {
            HasError = false;
            show(Strings.Play_WaitingForKeepUp);
            AppLog.Info("Launch", "waiting for keeping up with the server to finish");

            while (KeepUpBusy) await Task.Delay(TimeSpan.FromSeconds(1), ct);

            AppLog.Info("Launch", "keeping up with the server finished; starting");
            return true;
        }
        finally
        {
            IsWaitingForKeepUp = false;
        }
    }
}
