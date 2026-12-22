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

    private int _leftoversRead;

    public async Task RefreshLeftoversAsync()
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

        OfferProfileClean = false;
        if (await ProfileCleanOffer.AskAndCleanAsync(installPath, b => IsBusy = b, m => Message = m ?? "") is { } said)
            Message = said;

        await RefreshLeftoversAsync();
        await RefreshKeptAsync();
    }

    [ObservableProperty]
    private bool _hasKeptContent;

    private ProfileKeptOffer _keptOffer = ProfileKeptOffer.None;

    private int _keptRead;

    // What a clean kept in the selected profile. Not for a profile on a connected server.
    public async Task RefreshKeptAsync()
    {
        var read = ++_keptRead;
        var offer = IsRemotePlay || SelectedProfile is not { } selected
            ? ProfileKeptOffer.None
            : await ProfileKeptOffer.ForProfileAsync(selected.Profile.ProfileId);
        if (read != _keptRead) return;

        _keptOffer = offer;
        HasKeptContent = !_keptOffer.IsEmpty;
    }

    [RelayCommand]
    private async Task PutBackKeptAsync()
    {
        if (await _keptOffer.OfferAsync() is { } said) Message = said;
        await RefreshKeptAsync();
    }
}
