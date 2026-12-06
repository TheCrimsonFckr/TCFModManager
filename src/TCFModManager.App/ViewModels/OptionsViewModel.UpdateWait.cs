using CommunityToolkit.Mvvm.ComponentModel;
using TCFModManager.App.Localization;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;

namespace TCFModManager.App.ViewModels;

public partial class OptionsViewModel
{
    public IReadOnlyList<UpdateWaitItem> UpdateWaitOptions { get; } =
    [
        new(nameof(Strings.Options_UpdateWaitOff), 0),
        new(nameof(Strings.Options_UpdateWaitOneDay), 1),
        new(nameof(Strings.Options_UpdateWaitTwoDays), 2),
        new(nameof(Strings.Options_UpdateWaitThreeDays), 3),
        new(nameof(Strings.Options_UpdateWaitSevenDays), 7),
    ];

    [ObservableProperty]
    private UpdateWaitItem? _selectedUpdateWait;

    partial void OnSelectedUpdateWaitChanged(UpdateWaitItem? value)
    {
        if (!_loaded || value is null) return;
        AppServices.UpdateWait.SetDays(value.Days);
    }

    // OPEN-87 A-Q1.
    public IReadOnlyList<ServerRunningItem> ServerRunningOptions { get; } =
    [
        new(nameof(Strings.Options_ServerRunningWait), ServerRunningOnUpdate.Wait),
        new(nameof(Strings.Options_ServerRunningStop), ServerRunningOnUpdate.StopInstallStart),
    ];

    [ObservableProperty]
    private ServerRunningItem? _selectedServerRunning;

    partial void OnSelectedServerRunningChanged(ServerRunningItem? value)
    {
        if (!_loaded || value is null) return;

        var settings = _settings.Load();
        if (settings.WhenServerRunning == value.Value) return;

        settings.WhenServerRunning = value.Value;
        _settings.Save(settings);
        AppLog.Info("Install", $"when an update finds the server running: {value.Value}");
        AppServices.ServerRun.SettingChanged(value.Value);
    }
}
