using System.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TCFModManager.App.Services;

namespace TCFModManager.App.ViewModels;

public partial class ModListsViewModel
{
    public bool SelectionIsKeptUp => ServerAutoUpdater.KeepsUp(Selected?.List);

    public bool ShowPreviewButton => ShowPreviewStep && !SelectionIsKeptUp;

    public bool ShowApplyButton => StepIsApply && !SelectionIsKeptUp;

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);

        if (e.PropertyName is nameof(ShowPreviewStep) or nameof(StepIsApply) or nameof(SelectionIsKeptUp))
        {
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(ShowPreviewButton)));
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(ShowApplyButton)));
        }
    }

    [RelayCommand]
    private async Task KeepUpNowAsync()
    {
        if (Selected?.List is not { } list) return;

        ClearPlan();
        await AppServices.ServerAutoUpdate.RunNowAsync(list);
        StatusMessage = AppServices.ServerAutoUpdate.Summary ?? string.Empty;
        Refresh(list.Id);
    }

    private void HookKeepUp() =>
        PropertyChangedEventManager.AddHandler(AppServices.ServerMap, OnServerMapChanged, string.Empty);

    private void OnServerMapChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or "" or nameof(ServerMapGateViewModel.KeepUpWithServer) or nameof(ServerMapGateViewModel.List))
            OnPropertyChanged(nameof(SelectionIsKeptUp));
    }

    [RelayCommand]
    private void TurnOffKeepUp() => AppServices.ServerMap.KeepUpWithServer = false;
}
