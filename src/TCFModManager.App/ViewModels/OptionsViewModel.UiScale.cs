using CommunityToolkit.Mvvm.ComponentModel;
using TCFModManager.App.Localization;

namespace TCFModManager.App.ViewModels;

public partial class OptionsViewModel
{
    private bool _uiScaleHooked;
    private bool _syncingUiScale;

    public IReadOnlyList<UiScaleOptionItem> UiScaleOptions { get; } =
        [.. UiScale.Steps.Select(percent => new UiScaleOptionItem(percent)), new UiScaleOptionItem(null)];

    [ObservableProperty]
    private UiScaleOptionItem? _selectedUiScale;

    public string? UiScaleNote => UiScale.MatchesWindows && UiScale.WindowsTextSize > UiScale.Max
        ? LocalizationService.Text(Strings.Options_UiScaleAboveMax, UiScale.WindowsTextSize, UiScale.Max)
        : null;

    partial void OnSelectedUiScaleChanged(UiScaleOptionItem? value)
    {
        if (!_loaded || _syncingUiScale || value is null) return;

        if (value.Percent is { } percent) UiScale.SetFixed(percent);
        else UiScale.SetMatchesWindows();
    }

    private void HookUiScale()
    {
        SyncUiScale();

        if (_uiScaleHooked) return;
        _uiScaleHooked = true;

        UiScale.Changed += (_, _) => SyncUiScale();
    }

    private void SyncUiScale()
    {
        _syncingUiScale = true;
        try
        {
            foreach (var option in UiScaleOptions) option.RefreshLabel();
            SelectedUiScale = UiScaleOptions.First(o => UiScale.MatchesWindows ? o.Percent is null : o.Percent == UiScale.Fixed);
        }
        finally
        {
            _syncingUiScale = false;
        }

        OnPropertyChanged(nameof(UiScaleNote));
    }
}
