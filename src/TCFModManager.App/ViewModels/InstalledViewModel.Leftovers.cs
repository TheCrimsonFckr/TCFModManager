using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TCFModManager.App.Services;

namespace TCFModManager.App.ViewModels;

//
// OPEN-97: a warning when profiles hold what mods that are off or gone left in them, opening the
// shared clean-up window.
//
public partial class InstalledViewModel
{
    [ObservableProperty]
    private bool _hasProfileLeftovers;

    private int _leftoversRead;

    private async Task RefreshLeftoversAsync()
    {
        var read = ++_leftoversRead;
        var installPath = AppServices.SptEnvironment.InstallPath;
        if (string.IsNullOrWhiteSpace(installPath))
        {
            HasProfileLeftovers = false;
            return;
        }

        var offer = await ProfileCleanOffer.ForWhatIsGoneAsync(installPath);
        if (read != _leftoversRead) return;

        HasProfileLeftovers = offer is { Picks.Count: > 0 };
    }

    [RelayCommand]
    private async Task CleanProfileLeftoversAsync()
    {
        var installPath = AppServices.SptEnvironment.InstallPath;
        if (string.IsNullOrWhiteSpace(installPath)) return;

        if (await ProfileCleanOffer.AskAndCleanAsync(installPath, b => IsBusy = b, m => StatusMessage = m) is { } said)
            StatusMessage = said;

        await RefreshLeftoversAsync();
    }
}
