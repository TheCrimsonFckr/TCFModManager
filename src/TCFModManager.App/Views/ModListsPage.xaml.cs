using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using TCFModManager.App.ViewModels;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;

namespace TCFModManager.App.Views;

public partial class ModListsPage : Page
{
    public ModListsViewModel ViewModel { get; } = new();

    public ModListsPage()
    {
        InitializeComponent();
        DataContext = ViewModel;

        //
        // Registered on the Page with handledEventsToo rather than as a bubbling MouseWheel
        // attribute in XAML: ui:TextBox marks the bubbling wheel event handled even with nothing to
        // scroll, so hovering the name box would otherwise swallow it. Same fix as ConfigsPage.
        //
        AddHandler(PreviewMouseWheelEvent, new MouseWheelEventHandler(Page_PreviewMouseWheel), handledEventsToo: true);

        // The page is kept alive between visits, so the running-SPT watch is stopped when it goes
        // off screen rather than left polling behind every other page.
        ApplyRowTemplate();
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ModListsViewModel.CompactRows)) ApplyRowTemplate();
        };

        Loaded += (_, _) => ViewModel.PageShown();
        Unloaded += (_, _) => ViewModel.PageHidden();
    }

    private void ApplyRowTemplate() =>
        EntriesBox.ItemTemplate = (DataTemplate)FindResource(ViewModel.CompactRows ? "EntryCompactTemplate" : "EntryCardTemplate");

    private void ShowKeepUpAsks_Click(object sender, RoutedEventArgs e) => AppNavigation.Navigate(typeof(ServerMapPage));

    private void OpenMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { ContextMenu: { } menu } button) return;

        menu.DataContext = button.DataContext;
        menu.MinWidth = button.ActualWidth;
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void ScopeTick_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton { DataContext: ModListEntryRowViewModel row, Tag: ModListEntryScope machine } button) return;

        if (!ViewModel.ToggleScope(row, machine))
            button.SetCurrentValue(ToggleButton.IsCheckedProperty, row.Entry.EffectiveScope.HasFlag(machine));
    }

    private void RenameBox_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is not true || sender is not TextBox box) return;

        box.Dispatcher.BeginInvoke(() =>
        {
            box.Focus();
            box.SelectAll();
        }, DispatcherPriority.Input);
    }

    private void ImportRequested(object? sender, EventArgs e)
    {
        if (!IsLoaded) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (AppNavigation.TakeImportLink() is { } link) ViewModel.ImportFromSpModLink(link);
        });
    }

    private async void ModListsPage_Loaded(object sender, RoutedEventArgs e)
    {
        AppNavigation.ImportListRequested -= ImportRequested;
        AppNavigation.ImportListRequested += ImportRequested;

        if (AppNavigation.TakeImportLink() is { } link)
        {
            ViewModel.Refresh();
            _ = Dispatcher.BeginInvoke(() => ViewModel.ImportFromSpModLink(link));
            return;
        }

        if (AppNavigation.TakeReviewList() is { } review)
        {
            await ViewModel.ReviewAsync(review);
            return;
        }

        ViewModel.Refresh();
    }

    //
    // Sends the wheel to whichever list the pointer is nearest, so scrolling works anywhere on the
    // page rather than only directly over a list.
    //
    // The right-hand column holds two lists in one cell - the selected list's contents and, after a
    // preview, the plan - so which one is on screen decides where the wheel goes.
    //
    // An entry's card links to its page on sp-mod, as the import window's cards do.
    private void OpenEntryPage_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ModListEntryRowViewModel { Url: { } url }) return;

        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLog.Warn("ModLists", $"couldn't open {url}: {ex.Message}");
        }
    }

    private void Page_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled) return;

        ListBox? right = PlanBox.IsVisible ? PlanBox : EntriesBox.IsVisible ? EntriesBox : null;

        var target = right is not null && (right.IsMouseOver || !ListsBox.IsMouseOver)
            ? Scroller(right)
            : Scroller(ListsBox);

        if (target is null || target.ScrollableHeight <= 0) return;

        Scroll(target, e.Delta);
        e.Handled = true;
    }

    //
    // One wheel notch, in whatever unit the scroller counts in.
    //
    // Every list on this page is a ListBox, and a ListBox's own style turns CanContentScroll on, so
    // its VerticalOffset counts rows rather than pixels. Handing that a raw wheel delta - 120 a
    // notch - asks it to move 120 rows, which lands at the bottom from anywhere: the list looked
    // like it was snapping rather than scrolling.
    //
    // Three rows a notch is what Windows scrolls elsewhere. A pixel scroller keeps the delta it was
    // given, so the named ScrollViewers on the other pages still feel exactly as they did.
    //
    private static void Scroll(ScrollViewer target, int delta)
    {
        var amount = target.CanContentScroll ? Math.Sign(delta) * 3.0 : delta;

        target.ScrollToVerticalOffset(target.VerticalOffset - amount);
    }

    private static ScrollViewer? Scroller(DependencyObject root)
    {
        if (root is ScrollViewer found) return found;

        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            if (Scroller(System.Windows.Media.VisualTreeHelper.GetChild(root, i)) is { } child) return child;
        }

        return null;
    }
}
