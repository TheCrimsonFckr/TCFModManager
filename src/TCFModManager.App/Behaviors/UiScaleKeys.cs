using System.Windows;
using System.Windows.Input;
using TCFModManager.App.Localization;
using Wpf.Ui.Controls;

namespace TCFModManager.App.Behaviors;

internal static class UiScaleKeys
{
    private const int WheelNotch = 120;

    private static bool _registered;
    private static int _wheel;
    private static SnackbarPresenter? _presenter;
    private static Snackbar? _snackbar;

    public static void Register()
    {
        if (_registered) return;
        _registered = true;

        EventManager.RegisterClassHandler(typeof(Window), UIElement.PreviewKeyDownEvent, new KeyEventHandler(OnPreviewKeyDown));
        EventManager.RegisterClassHandler(typeof(Window), UIElement.PreviewMouseWheelEvent, new MouseWheelEventHandler(OnPreviewMouseWheel));
    }

    public static void UseSnackbars(SnackbarPresenter presenter) => _presenter = presenter;

    public static bool ControlHeld
    {
        get
        {
            var modifiers = Keyboard.Modifiers;
            return (modifiers & ModifierKeys.Control) != 0 && (modifiers & (ModifierKeys.Alt | ModifierKeys.Windows)) == 0;
        }
    }

    private static void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled) return;

        if (!ControlHeld) return;

        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        Action? step = e.Key switch
        {
            Key.OemPlus or Key.Add => UiScale.StepUp,
            Key.OemMinus or Key.Subtract when !shift => UiScale.StepDown,
            Key.D0 or Key.NumPad0 when !shift => UiScale.Reset,
            _ => null,
        };
        if (step is null) return;

        e.Handled = true;
        step();
        ShowSize();
    }

    private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled) return;

        if (!ControlHeld) return;

        e.Handled = true;

        if (Math.Sign(e.Delta) != Math.Sign(_wheel)) _wheel = 0;
        _wheel += e.Delta;
        if (Math.Abs(_wheel) < WheelNotch) return;

        _wheel = 0;
        if (e.Delta > 0) UiScale.StepUp();
        else UiScale.StepDown();
        ShowSize();
    }

    private static void ShowSize()
    {
        if (_presenter is null) return;

        var text = LocalizationService.Text(Strings.UiScale_SizeChanged, UiScale.Percent);

        if (_snackbar is { IsShown: true } shown)
        {
            shown.Title = text;
            return;
        }

        _snackbar = new Snackbar(_presenter)
        {
            Title = text,
            Icon = new SymbolIcon { Symbol = SymbolRegular.TextFontSize24 },
            Timeout = TimeSpan.FromSeconds(2),
            IsCloseButtonEnabled = false,
        };
        _snackbar.Show(true);
    }
}
