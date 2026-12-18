using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using TCFModManager.App.Services;
using TCFModManager.Core.Models;

namespace TCFModManager.App.Behaviors;

//
// OPEN-76 R11: the sp-mod actions button on a card. Set ModId on a button: a click opens
// SpModActionsFlyout on that mod's sp-mod page, and resting the pointer on it starts the page loading.
// With IsAddon set, ModId is an addon's id and the addon's page opens (OPEN-89 D10).
//
public static class SpModActions
{
    private static readonly TimeSpan RestDelay = TimeSpan.FromMilliseconds(400);

    private static readonly DispatcherTimer Rest = new() { Interval = RestDelay };

    private static ListingKey? _resting;

    private static readonly HashSet<ButtonBase> Shown = [];

    public static readonly DependencyProperty ModIdProperty = DependencyProperty.RegisterAttached(
        "ModId", typeof(int?), typeof(SpModActions), new PropertyMetadata(null, OnModIdChanged));

    public static readonly DependencyProperty IsAddonProperty = DependencyProperty.RegisterAttached(
        "IsAddon", typeof(bool), typeof(SpModActions), new PropertyMetadata(false, OnIsAddonChanged));

    static SpModActions()
    {
        Rest.Tick += (_, _) =>
        {
            Rest.Stop();
            if (_resting is { } key) SpModActionsFlyout.Preload(key);
        };

        AppServices.EndorsedMods.Changed += key =>
        {
            foreach (var button in Shown.ToList())
                if (key is null || KeyOf(button) == key) ShowEndorsed(button);
        };
    }

    public static int? GetModId(DependencyObject element) => (int?)element.GetValue(ModIdProperty);

    public static void SetModId(DependencyObject element, int? value) => element.SetValue(ModIdProperty, value);

    public static bool GetIsAddon(DependencyObject element) => (bool)element.GetValue(IsAddonProperty);

    public static void SetIsAddon(DependencyObject element, bool value) => element.SetValue(IsAddonProperty, value);

    private static ListingKey? KeyOf(DependencyObject element) =>
        GetModId(element) is { } id ? new ListingKey(id, GetIsAddon(element)) : null;

    private static void OnIsAddonChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ButtonBase button) ShowEndorsed(button);
    }

    private static void OnModIdChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ButtonBase button) return;

        button.Click -= Click;
        button.MouseEnter -= Enter;
        button.MouseLeave -= Leave;
        button.Loaded -= Loaded;
        button.Unloaded -= Unloaded;

        if (e.NewValue is null)
        {
            Shown.Remove(button);
            return;
        }

        button.Click += Click;
        button.MouseEnter += Enter;
        button.MouseLeave += Leave;
        button.Loaded += Loaded;
        button.Unloaded += Unloaded;

        if (button.IsLoaded) Shown.Add(button);
        ShowEndorsed(button);
    }

    private static void Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not ButtonBase button) return;

        Shown.Add(button);
        ShowEndorsed(button);
    }

    private static void Unloaded(object sender, RoutedEventArgs e)
    {
        if (sender is ButtonBase button) Shown.Remove(button);
    }

    private static void ShowEndorsed(ButtonBase button)
    {
        var icon = button.Content as Wpf.Ui.Controls.SymbolIcon
            ?? (button as Wpf.Ui.Controls.Button)?.Icon as Wpf.Ui.Controls.SymbolIcon;
        if (icon is null) return;

        icon.Filled = KeyOf(button) is { } key && AppServices.EndorsedMods.Contains(key.Id, key.IsAddon);
    }

    private static void Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ButtonBase button || KeyOf(button) is not { } key) return;

        e.Handled = true;
        Rest.Stop();
        SpModActionsFlyout.Open(button, key);
    }

    private static void Enter(object sender, MouseEventArgs e)
    {
        if (sender is not ButtonBase button || KeyOf(button) is not { } key) return;

        _resting = key;
        Rest.Stop();
        Rest.Start();
    }

    private static void Leave(object sender, MouseEventArgs e)
    {
        Rest.Stop();
        _resting = null;
    }
}
