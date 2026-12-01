using TCFModManager.App.Localization;

namespace TCFModManager.App.ViewModels;

public sealed class UiScaleOptionItem(int? percent) : LocalizedViewModel
{
    public int? Percent { get; } = percent;

    public string Label => Percent is { } value
        ? LocalizationService.Text(Strings.Options_UiScalePercent, value)
        : LocalizationService.Text(Strings.Options_UiScaleMatchWindows, UiScale.WindowsTextSize);

    public void RefreshLabel() => OnPropertyChanged(nameof(Label));

    public override string ToString() => Label;
}
