using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using TCFModManager.App.Localization;
using TCFModManager.App.Services;
using TCFModManager.Core.Services;

namespace TCFModManager.App.ViewModels;

//
// OPEN-81 Q8: starting SPT from the app waits while keeping up with the server is installing and
// updating, so nothing it installs is left waiting for SPT to close.
//
public partial class PlayViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartServer))]
    [NotifyPropertyChangedFor(nameof(CanStartClient))]
    [NotifyPropertyChangedFor(nameof(CanStartHeadlessNow))]
    private bool _isWaitingForKeepUp;

    public bool CanStartHeadlessNow => !IsWaitingForKeepUp;

    // False when another start is already waiting, so a second press does nothing.
    private async Task<bool> WaitForKeepUpAsync(Action<string> show, CancellationToken ct = default)
    {
        var updater = AppServices.ServerAutoUpdate;
        if (IsWaitingForKeepUp) return false;
        if (!updater.IsRunning) return true;

        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        void OnChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ServerAutoUpdater.IsRunning) && !updater.IsRunning) done.TrySetResult();
        }

        updater.PropertyChanged += OnChanged;
        IsWaitingForKeepUp = true;

        try
        {
            if (!updater.IsRunning) return true;

            HasError = false;
            show(Strings.Play_WaitingForKeepUp);
            AppLog.Info("Launch", "waiting for keeping up with the server to finish");

            using (ct.Register(() => done.TrySetCanceled(ct)))
                await done.Task;

            AppLog.Info("Launch", "keeping up with the server finished; starting");
            return true;
        }
        finally
        {
            updater.PropertyChanged -= OnChanged;
            IsWaitingForKeepUp = false;
        }
    }
}
