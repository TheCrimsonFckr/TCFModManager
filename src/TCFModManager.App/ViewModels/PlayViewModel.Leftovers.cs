using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TCFModManager.App.Services;

namespace TCFModManager.App.ViewModels;

//
// OPEN-97: the Profile page's warning when profiles hold what mods that are off or gone left in
// them, opening the shared clean-up window.
//
public partial class PlayViewModel
{
    [ObservableProperty]
    private bool _hasProfileLeftovers;

    public async Task RefreshLeftoversAsync()
    {
        var installPath = AppServices.SptEnvironment.InstallPath;
        if (string.IsNullOrWhiteSpace(installPath))
        {
            HasProfileLeftovers = false;
            return;
        }

        var offer = await ProfileCleanOffer.ForWhatIsGoneAsync(installPath);
        HasProfileLeftovers = offer is { Picks.Count: > 0 };
    }

    [RelayCommand]
    private async Task CleanProfileLeftoversAsync()
    {
        var installPath = AppServices.SptEnvironment.InstallPath;
        if (string.IsNullOrWhiteSpace(installPath)) return;

        if (await ProfileCleanOffer.AskAndCleanAsync(installPath, b => IsBusy = b, m => Message = m ?? "") is { } said)
            Message = said;

        await RefreshLeftoversAsync();
    }
}
