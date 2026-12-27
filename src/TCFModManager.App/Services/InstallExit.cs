using System.Windows;
using System.Windows.Threading;
using TCFModManager.App.Views;
using TCFModManager.Core.Services;

namespace TCFModManager.App.Services;

//
// OPEN-103 S11 (R6): the app closing, or restarting for its own update, while a mod is being installed
// or another change to the install is under way. That change finishes first and no other one starts.
//
internal static class InstallExit
{
    public static bool IsFinishing { get; private set; }

    // False when nothing is under way and the app can close now. Otherwise says so, and closes it afterwards.
    public static bool ClosesLater()
    {
        if (IsFinishing) return true;

        var holder = InstallGate.Holder;
        var finished = InstallGate.CloseAsync();
        if (finished.IsCompleted) return false;

        IsFinishing = true;
        _ = CloseAfterAsync(finished, holder);
        return true;
    }

    // Before the app restarts for its own update. say gets the sentence for the wait.
    public static async Task FinishAsync(Action<string> say, CancellationToken ct)
    {
        var holder = InstallGate.Holder;
        var finished = InstallGate.CloseAsync();
        if (finished.IsCompleted) return;

        AppLog.Info("AppUpdate", $"waiting for {holder?.Work} {holder?.Name} to finish before restarting");
        say(Waiting(holder));
        await finished.WaitAsync(ct);
        await SettleAsync();
    }

    private static async Task CloseAfterAsync(Task finished, InstallGateHolder? holder)
    {
        FinishingWindow? notice = null;
        try
        {
            AppLog.Info("App", $"closing once {holder?.Work} {holder?.Name} has finished");
            notice = FinishingWindow.Open(Waiting(holder), KeepsDownloads(holder));
            await finished;
            await SettleAsync();
        }
        catch (Exception ex)
        {
            AppLog.Error("App", "waiting for a change to finish before closing failed", ex);
            await finished;
        }

        notice?.Done();
        AppTray.End();
    }

    private static string Waiting(InstallGateHolder? holder) =>
        ModInstallWording.Waiting(holder ?? new InstallGateHolder(InstallWork.Undo, null));

    private static bool KeepsDownloads(InstallGateHolder? holder) =>
        AppServices.DownloadQueue.Items.Count(i => !i.IsFinished) > (holder?.Work == InstallWork.Install ? 1 : 0);

    // Lets the pages note what the change did before the app goes.
    private static async Task SettleAsync()
    {
        await Task.Delay(300);
        if (Application.Current?.Dispatcher is { } dispatcher) await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }
}
