using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Threading;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;

namespace TCFModManager.App.Services;

//
// OPEN-81 Q7: "Restart the headless to finish". On a headless machine keeping up with the server, when
// what keep up installed is waiting for the headless to close, the headless is restarted between raids:
// FikaHeadlessManager.exe first, so it can't start the game again, then the headless game itself, then
// the waiting installs (and any turn-offs) finish, then the manager starts again.
//
// "Between raids" is the server's answer (S1): /fika/headless/get over the Server Map connection,
// matched on the ProfileId in this install's HeadlessConfig.json. No answer means no restart.
//
public sealed class HeadlessRestarter
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan FinishWait = TimeSpan.FromMinutes(30);

    private bool _busy;

    // The log has said the server can't answer; said again only after it has, or for the next install.
    private bool _saidNoAnswer;

    public HeadlessRestarter()
    {
        if (Application.Current?.Dispatcher is { } dispatcher)
            _ = new DispatcherTimer(CheckInterval, DispatcherPriority.Background, OnTick, dispatcher);
    }

    private async void OnTick(object? sender, EventArgs e)
    {
        if (_busy) return;
        _busy = true;

        try
        {
            await CheckAsync();
        }
        catch (Exception ex)
        {
            AppLog.Warn("ServerMap", $"keep up: restarting the headless failed: {ex.Message}");
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task CheckAsync()
    {
        var updater = AppServices.ServerAutoUpdate;
        var settings = new SettingsService().Load();
        var map = settings.ServerMap;

        if (!map.KeepUpWithServer || !map.RestartHeadlessToFinish || !settings.Roles.HasFlag(InstallRoles.Headless)
            || !(updater.IsOnlyWaitingForSpt || (!updater.IsRunning && updater.LastRun is { WaitingForSpt.Count: > 0 })))
        {
            updater.IsWaitingForHeadlessRaid = false;
            _saidNoAnswer = false;
            return;
        }

        var installPath = AppServices.SptEnvironment.InstallPath;
        var blockers = ModInstallService.RunningBlockers(installPath);
        if (blockers.Count == 0) return;

        if (blockers.Any(b => !b.StartsWith("EscapeFromTarkov", StringComparison.OrdinalIgnoreCase)))
        {
            AppLog.Debug("ServerMap", $"keep up: not restarting the headless - {string.Join(", ", blockers)} also running");
            return;
        }

        var manager = SptLaunchService.Describe(installPath, SptLaunchTarget.Headless, settings.HeadlessLauncherPath);
        if (manager.Problem != SptLaunchProblem.None || manager.ExePath is null) return;

        var (inRaid, error) = await InRaidAsync(map, Path.GetDirectoryName(manager.ExePath));
        if (inRaid is null)
        {
            if (!_saidNoAnswer)
                AppLog.Info("ServerMap", "keep up: can't tell whether the headless is in a raid "
                    + $"({(error is null ? "no pinned server" : $"{error.GetType().Name}, {error.Message}")}); not restarting it, and asking again every minute");
            _saidNoAnswer = true;
            return;
        }

        _saidNoAnswer = false;

        if (updater.IsWaitingForHeadlessRaid != inRaid.Value)
            AppLog.Info("ServerMap", inRaid.Value
                ? "keep up: the headless is in a raid; restarting it to finish installing once the raid ends"
                : "keep up: the headless is between raids");

        updater.IsWaitingForHeadlessRaid = inRaid.Value;
        if (inRaid.Value) return;

        await RestartAsync(installPath, settings.HeadlessLauncherPath, manager.IsRunning);
    }

    private static async Task<(bool? InRaid, Exception? Error)> InRaidAsync(ServerMapSettings map, string? headlessRoot)
    {
        if (!map.IsConfigured || string.IsNullOrWhiteSpace(map.PinnedThumbprint))
        {
            AppLog.Debug("ServerMap", "keep up: can't ask whether the headless is in a raid - no pinned server");
            return (null, null);
        }

        try
        {
            using var api = SptLauncherApi.Pinned(SptLauncherApi.AddressOf(map.Host!, map.Port), map.PinnedThumbprint);
            var headlesses = await api.FikaHeadlessesAsync();
            return (FikaHeadless.IsInRaid(headlesses, FikaHeadless.ReadProfileId(headlessRoot)), null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            AppLog.Debug("ServerMap", $"keep up: couldn't ask the server whether the headless is in a raid: {ex.Message}");
            return (null, ex);
        }
    }

    private static async Task RestartAsync(string? installPath, string? headlessLauncherPath, bool managerWasRunning)
    {
        var updater = AppServices.ServerAutoUpdate;
        AppLog.Info("ServerMap", "keep up: restarting the headless between raids to finish installing");

        var closed = await Task.Run(() =>
        {
            if (managerWasRunning)
            {
                var stop = SptLaunchService.Stop(installPath, SptLaunchTarget.Headless, headlessLauncherPath);
                AppLog.Info("ServerMap", $"keep up: {stop.Info.ProcessName} {(stop.Problem == SptLaunchProblem.None ? "closed" : $"not closed ({stop.Problem})")}");
            }

            return SptLaunchService.CloseHeadlessGames(installPath);
        });

        AppLog.Info("ServerMap", $"keep up: closed {closed} headless game(s)");

        await WaitForRunAsync();

        if (updater.LastRun is { WaitingForSpt.Count: > 0 })
        {
            await AppServices.ServerMap.KeepUpPollAsync();
            await WaitForRunAsync();
        }

        updater.IsWaitingForHeadlessRaid = false;
        updater.HeadlessRestartedAt = DateTimeOffset.Now;

        if (!managerWasRunning && closed == 0) return;

        var start = SptLaunchService.Launch(installPath, SptLaunchTarget.Headless, headlessLauncherPath);
        AppLog.Info("ServerMap", start.Started
            ? "keep up: started the headless again"
            : $"keep up: couldn't start the headless again ({start.Problem})");
    }

    private static async Task WaitForRunAsync()
    {
        var until = DateTime.UtcNow + FinishWait;
        while (AppServices.ServerAutoUpdate.IsRunning && DateTime.UtcNow < until)
            await Task.Delay(TimeSpan.FromSeconds(2));

        if (AppServices.ServerAutoUpdate.IsRunning)
            AppLog.Warn("ServerMap", $"keep up: still running after {FinishWait.TotalMinutes:0} minutes; starting the headless anyway");
    }
}
