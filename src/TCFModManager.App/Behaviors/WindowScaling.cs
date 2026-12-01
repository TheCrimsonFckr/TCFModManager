using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace TCFModManager.App.Behaviors;

internal static class WindowScaling
{
    private sealed record BaseSize(
        double Width, double Height, double MinWidth, double MinHeight, double MaxHeight, object Formatting, bool IsMain);

    private static readonly DependencyProperty BaseProperty = DependencyProperty.RegisterAttached(
        "Base", typeof(BaseSize), typeof(WindowScaling), new PropertyMetadata(null));

    private static bool _registered;

    public static void Register()
    {
        if (_registered) return;
        _registered = true;

        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnWindowLoaded), true);
    }

    public static void Attach(Window window)
    {
        if (window.GetValue(BaseProperty) is not null) return;

        var baseSize = new BaseSize(
            window.Width, window.Height, window.MinWidth, window.MinHeight, window.MaxHeight,
            window.ReadLocalValue(TextOptions.TextFormattingModeProperty), window is MainWindow);
        window.SetValue(BaseProperty, baseSize);

        Apply(window, baseSize);

        EventHandler changed = (_, _) => Apply(window, baseSize);
        UiScale.Changed += changed;
        window.Closed += (_, _) => UiScale.Changed -= changed;
    }

    private static void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Window window || window.GetValue(BaseProperty) is not null) return;

        Attach(window);

        if (UiScale.Percent != UiScale.Min)
            window.Dispatcher.InvokeAsync(() => Recentre(window), DispatcherPriority.Loaded);
    }

    private static void Apply(Window window, BaseSize baseSize)
    {
        var factor = UiScale.Factor;
        var scaled = UiScale.Percent != UiScale.Min;
        var area = SystemParameters.WorkArea;

        if (window.Content is FrameworkElement root)
        {
            if (scaled)
            {
                var transform = new ScaleTransform(factor, factor);
                transform.Freeze();
                root.LayoutTransform = transform;
            }
            else
            {
                root.ClearValue(FrameworkElement.LayoutTransformProperty);
            }
        }

        window.MinWidth = Fit(baseSize.MinWidth, factor, area.Width);
        window.MinHeight = Fit(baseSize.MinHeight, factor, area.Height);

        if (!baseSize.IsMain)
        {
            window.Width = Fit(baseSize.Width, factor, area.Width);
            window.Height = Fit(baseSize.Height, factor, area.Height);
            window.MaxHeight = scaled ? Fit(baseSize.MaxHeight, factor, area.Height) : baseSize.MaxHeight;
        }

        if (scaled)
            window.SetValue(TextOptions.TextFormattingModeProperty, TextFormattingMode.Ideal);
        else if (baseSize.Formatting == DependencyProperty.UnsetValue)
            window.ClearValue(TextOptions.TextFormattingModeProperty);
        else
            window.SetValue(TextOptions.TextFormattingModeProperty, baseSize.Formatting);
    }

    private static double Fit(double value, double factor, double limit)
    {
        if (double.IsNaN(value)) return value;
        if (double.IsPositiveInfinity(value)) return limit;
        return Math.Min(value * factor, limit);
    }

    private static void Recentre(Window window)
    {
        if (window.WindowState != WindowState.Normal || window.WindowStartupLocation == WindowStartupLocation.Manual) return;

        var area = window.WindowStartupLocation == WindowStartupLocation.CenterOwner && window.Owner is { } owner
            ? ScreenRect(owner)
            : SystemParameters.WorkArea;

        window.Left = area.Left + (area.Width - window.ActualWidth) / 2;
        window.Top = area.Top + (area.Height - window.ActualHeight) / 2;
    }

    private static Rect ScreenRect(Window owner)
    {
        if (PresentationSource.FromVisual(owner)?.CompositionTarget is not { } target) return SystemParameters.WorkArea;

        var topLeft = target.TransformFromDevice.Transform(owner.PointToScreen(new Point(0, 0)));
        return new Rect(topLeft, new Size(owner.ActualWidth, owner.ActualHeight));
    }
}
