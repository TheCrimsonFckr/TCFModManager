using CommunityToolkit.Mvvm.ComponentModel;
using TCFModManager.App.Services;
using TCFModManager.Core.Services;

namespace TCFModManager.App.ViewModels;

public partial class OptionsViewModel
{
    [ObservableProperty]
    private bool _debugMode;

    // The file named verbose turned it on, so the switch can't turn it off.
    public bool IsDebugModeFromFile => AppLog.DebugFromFile;

    public bool CanSetDebugMode => !IsDebugModeFromFile;

    partial void OnDebugModeChanged(bool value)
    {
        if (!_loaded) return;

        var settings = _settings.Load();
        settings.DebugMode = value;
        _settings.Save(settings);

        DebugModeSwitch.Set(value);
        AppServices.SpModUsage.Refresh();
    }
}
