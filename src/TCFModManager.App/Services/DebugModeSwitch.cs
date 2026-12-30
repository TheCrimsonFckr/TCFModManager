using TCFModManager.App.ViewModels;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using TCFModManager.Core.SpModApi;

namespace TCFModManager.App.Services;

// The Debug mode switch in Options (OPEN-104).
public static class DebugModeSwitch
{
    public static void Set(bool on)
    {
        if (!on) AppLog.Info(DebugModeState.Area, "turned off in Options");

        AppLog.SetDebug(on);
        if (!on) return;

        try
        {
            foreach (var line in State().Lines()) AppLog.Info(DebugModeState.Area, line);
        }
        catch (Exception ex)
        {
            AppLog.Error(DebugModeState.Area, "couldn't write what the app is doing", ex);
        }

        _ = AskSpModAsync();
    }

    // SpModRequestLog writes the answer, or that a pause held the request back.
    private static async Task AskSpModAsync()
    {
        try
        {
            await SpModTraffic.AskAnywayAsync(() => AppServices.SpModApi.GetModAsync(SelfMod.ModId));
        }
        catch (Exception ex)
        {
            AppLog.Debug(DebugModeState.Area, $"the test request got no usable answer: {ex.Message}");
        }
    }

    private static DebugModeState State()
    {
        var catalog = AppServices.ModCache;
        var addons = AppServices.Addons;
        var queue = AppServices.DownloadQueue;
        var traffic = AppServices.SpModApi.Traffic;

        return new DebugModeState
        {
            AppVersion = AppVersion.Current,
            SptVersion = AppServices.SptEnvironment.InstalledVersion,
            System = Environment.OSVersion.ToString(),
            Wine = WineHost.Description,
            Catalog = new DebugModeRead
            {
                Held = catalog.AllMods.Count,
                IsLoaded = catalog.IsLoaded,
                IsReading = catalog.IsReading,
                Done = catalog.IsLoading ? catalog.LoadedCount : null,
                Total = catalog is { IsLoading: true, TotalCount: > 0 } ? catalog.TotalCount : null,
                WaitingFor = catalog.WaitingFor,
                LastRead = catalog.ReadAt,
            },
            Addons = new DebugModeRead
            {
                Held = addons.AllAddons.Count,
                IsLoaded = addons.IsLoaded,
                IsReading = addons.IsReading,
                LastRead = addons.ReadAt,
            },
            QueuePaused = queue.IsPaused,
            Downloads = [.. queue.Items.Where(i => !i.IsFinished).Select(Describe)],
            SpModPausedUntil = traffic.PausedUntil,
            SpModIsOff = traffic.Usage.IsOff,
            Requests = traffic.Requests.Recent(),
        };
    }

    private static DebugModeDownload Describe(DownloadQueueItemViewModel item) => new(
        item.ModName,
        item.VersionLabel,
        item.IsWaitingForSpt ? "WaitingForSpt" : item.IsTransferPaused ? "TransferPaused" : item.Status.ToString(),
        item.Progress,
        item.StatusMessage);
}
