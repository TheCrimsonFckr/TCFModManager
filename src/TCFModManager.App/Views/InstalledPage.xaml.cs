using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using TCFModManager.App.Behaviors;
using TCFModManager.App.Localization;
using TCFModManager.App.ViewModels;

namespace TCFModManager.App.Views;

public partial class InstalledPage : Page
{
    public InstalledViewModel ViewModel { get; } = new();

    // The Filters panel down the left of the results - see Behaviors/FilterSidePanel.
    private readonly FilterSidePanel _filters;

    // Drag/click state for the manual gesture on a group-view mod row (see ModRow_PreviewMouseMove
    // and ModRow_PreviewMouseLeftButtonUp) - WPF has no built-in "drag this ItemsControl row"
    // support, so this hand-rolls the standard press/move-past-a-threshold/release pattern that
    // lets the same row both open on a plain click and drag-to-another-group on a real drag. Only
    // used in group view; the flat grid's ListBox has its own click handling (SelectionChanged)
    // and no drag behavior.
    private Point _dragStart;
    private InstalledModCardViewModel? _dragCandidate;
    private bool _dragStarted;

    // Auto-scroll while a drag is in flight (see GroupsScrollViewer_DragOver and DragScroll_Tick):
    // holding a mod near the top or bottom edge of the group list scrolls it, so a group that's
    // off-screen can be reached without dropping the mod somewhere else first. The zone is how far
    // in from either edge counts as "near"; the step range is per tick, ramping from slow at the
    // inner boundary to fast right at the edge. The wheel does the same job under direct control -
    // see DragWheelHook.
    private const double DragScrollZone = 56;
    private const double DragScrollMinStep = 4;
    private const double DragScrollMaxStep = 26;
    private DispatcherTimer? _dragScrollTimer;
    private double _dragScrollStep;

    // The HwndSource the wheel hook is attached to, held only for as long as a drag is in flight so
    // the hook comes straight back off when it ends. See HookDragWheel.
    private HwndSource? _dragWheelSource;

    private const int WmMouseWheel = 0x020A;
    private const long MkControl = 0x0008;

    public InstalledPage()
    {
        DataContext = ViewModel;
        InitializeComponent();

        _filters = new FilterSidePanel(this, MoreFiltersToggle, FiltersHost, FiltersPanel, FiltersColumn);
        _filters.CloseWith(FiltersCloseButton);
        Services.SpModLinkSearch.Attach(SearchBox);

        // Registered directly on the Page (not via a XAML attribute on a specific element) so it's
        // the very first thing to see every wheel event over this page - PreviewMouseWheel tunnels
        // root-to-leaf, so this fires before any descendant's own bubble-phase handling, including
        // the internal ScrollViewer part several controls (ui:TextBox, ComboBox, ...) use for their
        // own content, which otherwise swallows the wheel event and marks it handled even when
        // there's nothing for that control itself to scroll. handledEventsToo:true on top of that
        // means it still runs even if something upstream in the tunnel already marked the event
        // handled. See Page_PreviewMouseWheel below.
        AddHandler(PreviewMouseWheelEvent, new MouseWheelEventHandler(Page_PreviewMouseWheel), true);

        // handledEventsToo:true is the point of registering these here rather than as XAML
        // attributes: Section_DragOver/Section_Drop below mark their events handled on the group
        // ui:Card, which sits between the dragged pointer and this ScrollViewer, so a normal
        // bubble-phase handler on the ScrollViewer would never run while over a card - i.e. over
        // exactly the part of the list where dragging actually happens.
        GroupsScrollViewer.AddHandler(DragOverEvent, new DragEventHandler(GroupsScrollViewer_DragOver), true);
        GroupsScrollViewer.AddHandler(DragLeaveEvent, new DragEventHandler(GroupsScrollViewer_DragLeave), true);
        GroupsScrollViewer.AddHandler(DropEvent, new DragEventHandler(GroupsScrollViewer_Drop), true);

        HookCardLayout();
    }

    //
    // The first visit scans straight away - there is nothing to show until it does. A return visit
    // waits for the page transition to finish and then only rescans if the install has changed,
    // since rebuilding every card is what stalled the animation.
    //
    private async void InstalledPage_Loaded(object sender, RoutedEventArgs e)
    {
        HookKeys();
        ViewModel.UpdateLayoutForWidth(ResultsItems.ActualWidth);

        if (!ViewModel.HasScanned)
        {
            await ViewModel.ScanCommand.ExecuteAsync(null);
            return;
        }

        await AppNavigation.AfterTransitionAsync();
        if (!IsLoaded) return;

        await ViewModel.RefreshOnReturnAsync();
    }

    //
    // In multi-select mode a click anywhere on a card ticks it, rather than only the small
    // checkbox in its header - the same hit target the card grid had before it became expandable.
    // Marked handled so the expander doesn't also open while you are picking mods.
    //
    // Outside select mode this does nothing and the click falls through to the expander, which is
    // what opens the card. The versions dialog is reached from "Details and versions" inside the
    // card, exactly as it already was in the List view.
    //
    //
    // Cards and List rows. Ctrl-click and Shift-click pick a mod in any mode, switching Multi select
    // on (OPEN-12 A1); in Multi select a plain click picks too. Marked handled so the expander doesn't
    // also open while you are picking mods.
    //
    private void Card_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: InstalledModCardViewModel mod }) return;

        // A button or the checkbox itself still does its own job; this only claims the rest of the
        // card. The expander's own header is a toggle button too - it is what opens the card - so it
        // is skipped, or a picking click on the header would only ever expand it.
        if (IsInsideButton(e.OriginalSource, ignoreTogglesOf: sender as DependencyObject)) return;

        if (!IsPickingClick()) return;

        ViewModel.ClickSelect(mod, range: Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        e.Handled = true;
    }

    private bool IsPickingClick() =>
        ViewModel.SelectionMode
        || Keyboard.Modifiers.HasFlag(ModifierKeys.Control)
        || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);

    //
    // OPEN-12 A1: Ctrl+A picks everything the filters match and Esc leaves Multi select - heard on
    // the window, since nothing in the lists takes keyboard focus. Not while typing in a box, where
    // Ctrl+A selects the text and Esc is the box's own.
    //
    private Window? _keyWindow;

    private void InstalledPage_Unloaded(object sender, RoutedEventArgs e)
    {
        if (_keyWindow is not null) _keyWindow.PreviewKeyDown -= Window_PreviewKeyDown;
        _keyWindow = null;
    }

    private void HookKeys()
    {
        if (_keyWindow is not null) return;

        _keyWindow = Window.GetWindow(this);
        if (_keyWindow is not null) _keyWindow.PreviewKeyDown += Window_PreviewKeyDown;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!IsVisible || Keyboard.FocusedElement is TextBoxBase or PasswordBox or ComboBox) return;

        if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control)
        {
            ViewModel.SelectAllFromKeyboard();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && ViewModel.SelectionMode)
        {
            ViewModel.SelectionMode = false;
            e.Handled = true;
        }
    }

    //
    // OPEN-12 A5: the right-click menu on a card, a group row or a List row - the card's own actions,
    // nothing new. Right-clicking one of several ticked mods acts on all the ticked ones.
    //
    private void Mod_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: InstalledModCardViewModel mod } element) return;

        var menu = new ContextMenu { PlacementTarget = element, Placement = PlacementMode.MousePoint };

        void Add(string header, string symbol, System.Windows.Input.ICommand command, object? parameter = null)
        {
            menu.Items.Add(new MenuItem
            {
                Header = header,
                Icon = new Wpf.Ui.Controls.SymbolIcon { Symbol = Enum.Parse<Wpf.Ui.Controls.SymbolRegular>(symbol) },
                Command = command,
                CommandParameter = parameter,
            });
        }

        void AddCopy(string header, string text)
        {
            var item = new MenuItem
            {
                Header = header,
                Icon = new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.Copy24 },
            };
            item.Click += (_, _) => CopyText.Copy(text);
            menu.Items.Add(item);
        }

        if (mod.IsSelected && ViewModel.SelectedCount > 1)
        {
            menu.Items.Add(new MenuItem { Header = ViewModel.SelectedCountLabel, IsEnabled = false });
            menu.Items.Add(new Separator());
            Add(Strings.Installed_UpdateSelected, "ArrowDownload24", ViewModel.UpdateSelectedCommand);
            Add(Strings.Installed_EnableSelected, "PlugConnected24", ViewModel.EnableSelectedCommand);
            Add(Strings.Installed_DisableSelected, "PlugDisconnected24", ViewModel.DisableSelectedCommand);
            menu.Items.Add(GroupMenu(mod));
            menu.Items.Add(ListMenu(mod));
            AddCopy(Strings.Copy_List, ViewModel.SelectedListText());
            menu.Items.Add(new Separator());
            Add(Strings.Installed_RemoveSelected, "Delete24", ViewModel.RemoveSelectedCommand);
        }
        else
        {
            Add(Strings.Installed_DetailsAndVersions, "Info24", ViewModel.ShowDetailsCommand, mod);
            if (mod.CanQuickUpdate) Add(mod.QuickUpdateToolTip, "ArrowDownload24", ViewModel.UpdateOneCommand, mod);
            if (InstalledViewModel.SkipMenuLabel(mod) is { } skip) Add(skip, "ArrowForward24", ViewModel.SkipUpdateCommand, mod);
            if (mod.SkippedVersion is not null) Add(Strings.Installed_StopSkipping, "ArrowReset24", ViewModel.StopSkippingCommand, mod);
            if (mod.WaitingVersion is { } waiting) Add(LocalizationService.Text(Strings.Installed_UpdateAnywayFormat, waiting), "ClockArrowDownload24", ViewModel.UpdateAnywayCommand, mod);
            if (InstalledViewModel.WaitMenuLabel(mod) is { } wait) Add(wait, "TimerOff24", ViewModel.ToggleUpdateWaitCommand, mod);
            if (InstalledViewModel.GoBackMenuLabel(mod) is { } goBack) Add(goBack, "History24", ViewModel.GoBackCommand, mod);
            Add(mod.DisableToggleTooltip, mod.DisableToggleGlyph, ViewModel.ToggleDisableCommand, mod);
            Add(mod.PinLabel, mod.PinGlyph, ViewModel.TogglePinCommand, mod);
            Add(mod.Note is null ? Strings.Installed_NoteAdd : Strings.Installed_NoteEdit, "Note24", ViewModel.EditNoteCommand, mod);
            if (ViewModel.FamilyMenuLabel(mod) is { } family) Add(family, "PuzzlePiece24", ViewModel.ShowFamilyCommand, mod);
            if (InstalledViewModel.CanLinkToPage(mod)) Add(Strings.ModLink_Menu, "Link24", ViewModel.LinkToPageCommand, mod);
            if (InstalledViewModel.CanLinkAddonFiles(mod)) Add(Strings.ModLink_AddonMenu, "Link24", ViewModel.LinkAddonFilesCommand, mod);
            foreach (var (addonId, addonName) in InstalledViewModel.LinkedAddonsOf(mod))
                Add(LocalizationService.Text(Strings.ModLink_EditAddonFilesFormat, addonName), "DocumentEdit24", ViewModel.EditAddonFilesCommand, (mod, addonId, addonName));
            menu.Items.Add(GroupMenu(mod));
            menu.Items.Add(ListMenu(mod));

            if (mod.ClientFolderLink is not null || mod.ServerFolderLink is not null || InstalledViewModel.ModPageUrl(mod) is not null)
                menu.Items.Add(new Separator());
            if (mod.ClientFolderLink is { } client) Add(Strings.Installed_ClientFolder, "FolderOpen24", ViewModel.OpenModFolderCommand, client);
            if (mod.ServerFolderLink is { } server) Add(Strings.Installed_ServerFolder, "FolderOpen24", ViewModel.OpenModFolderCommand, server);
            if (InstalledViewModel.ModPageUrl(mod) is not null) Add(Strings.Common_ViewModPage, "Open24", ViewModel.OpenModPageCommand, mod);

            menu.Items.Add(new Separator());
            AddCopy(Strings.Copy_Name, mod.DisplayTitle);
            if (mod.InstalledVersion is { Length: > 0 } version) AddCopy(Strings.Copy_Version, version);
            if (InstalledViewModel.ModPageUrl(mod) is { Length: > 0 } url) AddCopy(Strings.Browse_MenuCopyLink, url);
            if (mod.Guid is { Length: > 0 } guid) AddCopy(Strings.Browse_MenuCopyGuid, guid);

            // OPEN-12 A4 (R23): the author's page, and following them.
            if (mod.AuthorId is { } authorId)
            {
                menu.Items.Add(new Separator());
                Add(LocalizationService.Text(Strings.Author_MoreByFormat, mod.Author), "Person24", ViewModel.OpenAuthorCommand, mod);
                Add(LocalizationService.Text(
                        AppServices.Followed.IsFollowing(authorId) ? Strings.Author_UnfollowFormat : Strings.Author_FollowFormat, mod.Author),
                    AppServices.Followed.IsFollowing(authorId) ? "PersonDelete24" : "PersonAdd24",
                    ViewModel.ToggleFollowAuthorCommand, mod);
            }

            // OPEN-87 Part D: following the mod or addon itself.
            if (mod.ModId is { } followId)
            {
                if (mod.AuthorId is null) menu.Items.Add(new Separator());
                var following = AppServices.FollowedMods.IsFollowing(followId, mod.IsAddon);
                Add(mod.IsAddon
                        ? following ? Strings.Follow_MenuAddonStop : Strings.Follow_MenuAddon
                        : following ? Strings.Follow_MenuStop : Strings.Follow_Menu,
                    following ? "StarDismiss24" : "StarAdd24",
                    ViewModel.ToggleFollowModCommand, mod);
            }

            menu.Items.Add(new Separator());
            Add(Strings.Installed_Remove, "Delete24", ViewModel.RemoveCommand, mod);
        }

        menu.IsOpen = true;
        e.Handled = true;
    }

    private MenuItem GroupMenu(InstalledModCardViewModel mod)
    {
        var targets = ViewModel.GroupTargets(mod);
        var root = new MenuItem
        {
            Header = Strings.Installed_AddToGroup,
            Icon = new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.Folder24 },
        };

        foreach (var group in ViewModel.GroupsForMenu())
        {
            var item = new MenuItem
            {
                Header = GroupMenuHeader(group),
                IsCheckable = false,
                IsChecked = targets.All(t => t.GroupId == group.Id),
                Icon = Services.GroupIcons.Find(group.Icon) is { } icon
                    ? new Controls.GroupIconView { Key = icon.Key, Width = 16, Height = 16 }
                    : null,
            };
            var id = group.Id;
            item.Click += (_, _) => ViewModel.MoveModsToGroup(targets, id);
            root.Items.Add(item);
        }

        if (root.Items.Count > 0) root.Items.Add(new Separator());

        var create = new MenuItem
        {
            Header = Strings.Installed_NewGroupMenu,
            Icon = new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.FolderAdd24 },
        };
        create.Click += (_, _) => ViewModel.MoveModsToNewGroup(targets);
        root.Items.Add(create);

        if (targets.Any(t => t.IsGrouped))
        {
            var remove = new MenuItem { Header = Strings.Installed_RemoveFromGroup };
            remove.Click += (_, _) => ViewModel.MoveModsToGroup(targets, null);
            root.Items.Add(remove);
        }

        return root;
    }

    private MenuItem ListMenu(InstalledModCardViewModel mod)
    {
        var targets = ViewModel.GroupTargets(mod);
        var root = new MenuItem
        {
            Header = Strings.Installed_AddToList,
            Icon = new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.TextBulletListSquare24 },
        };

        foreach (var list in InstalledViewModel.ListsForMenu())
        {
            var item = new MenuItem
            {
                Header = list.Name,
                IsCheckable = false,
                IsChecked = InstalledViewModel.AllOnList(list, targets),
            };
            var id = list.Id;
            item.Click += (_, _) => ViewModel.ToggleOnList(targets, id);
            root.Items.Add(item);
        }

        if (root.Items.Count > 0) root.Items.Add(new Separator());

        var create = new MenuItem
        {
            Header = Strings.Installed_NewListMenu,
            Icon = new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.Add24 },
        };
        create.Click += (_, _) => ViewModel.AddToNewList(targets);
        root.Items.Add(create);

        return root;
    }

    private static object GroupMenuHeader(Core.Models.ModGroup group)
    {
        if (Services.GroupColors.Solid(group.Color) is not { } brush) return group.Name;

        var header = new StackPanel { Orientation = Orientation.Horizontal };
        header.Children.Add(new System.Windows.Shapes.Ellipse
        {
            Width = 8,
            Height = 8,
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Fill = brush,
        });
        header.Children.Add(new TextBlock { Text = group.Name, VerticalAlignment = VerticalAlignment.Center });
        return header;
    }

    // Endless (OPEN-12 A8): the next cards once the list is scrolled to within a screen of its end.
    private void CardsScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.ExtentHeight <= 0 || e.VerticalOffset + e.ViewportHeight * 2 < e.ExtentHeight) return;
        (DataContext as ViewModels.InstalledViewModel)?.LoadMore();
    }

    private void ResultsItems_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        ViewModel.UpdateLayoutForWidth(e.NewSize.Width);
    }

    private void CardsView_Click(object sender, RoutedEventArgs e) => ViewModel.ViewMode = InstalledViewMode.Cards;

    private void GroupsView_Click(object sender, RoutedEventArgs e) => ViewModel.ViewMode = InstalledViewMode.Groups;

    private void ListView_Click(object sender, RoutedEventArgs e) => ViewModel.ViewMode = InstalledViewMode.List;

    private void SelectMode_Click(object sender, RoutedEventArgs e) => ViewModel.SelectionMode = !ViewModel.SelectionMode;

    //
    // Undo a removal: with one held it is undone straight away; with several, a menu of them (newest
    // first) lets the user pick which one comes back.
    //
    private void UndoRemoval_Click(object sender, RoutedEventArgs e)
    {
        var command = ViewModel.UndoRemovalCommand;
        if (command.IsRunning) return;

        var held = ViewModel.HeldRemovals;
        if (held.Count <= 1)
        {
            command.Execute(null);
            return;
        }

        var menu = new ContextMenu
        {
            PlacementTarget = (UIElement)sender,
            Placement = PlacementMode.Bottom,
        };

        foreach (var item in held)
            menu.Items.Add(new MenuItem { Header = item.Label, Command = command, CommandParameter = item.Folder });

        menu.IsOpen = true;
    }

    // Lets the wheel scroll whichever of the two scrolling views is showing from anywhere on the
    // page - search box, filter row, group-management bar, directly over the list, all of it - by
    // driving that view's ScrollViewer ourselves unconditionally rather than only stepping in when
    // some other handler didn't already consume the event. Since this runs in the tunnel phase
    // before the ScrollViewer's own native wheel handling would otherwise fire, hovering directly
    // over the list also comes through here (and gets marked handled before the native handling
    // runs) - that's fine, we do the exact same scroll it would have, so there's no visible
    // difference and no double-scroll. Cards view scrolls the same way now that it is an
    // ItemsControl in its own ScrollViewer rather than a ListBox.
    private void Page_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (UiScaleKeys.ControlHeld) return;

        // The Filters panel scrolls itself when the window is too short for it.
        if (_filters.Contains(e.OriginalSource)) return;

        // So does a pinned filter's dropdown (OPEN-24): its own window, not the page's.
        if (e.OriginalSource is Visual source && PresentationSource.FromVisual(source) is { } from
            && !ReferenceEquals(from, PresentationSource.FromVisual(this))) return;

        var scroller = ViewModel.ViewMode switch
        {
            InstalledViewMode.Groups => GroupsScrollViewer,
            InstalledViewMode.List => ListScrollViewer,
            InstalledViewMode.Cards => CardsScrollViewer,
            _ => null,
        };

        if (scroller is null) return;

        scroller.ScrollToVerticalOffset(scroller.VerticalOffset - e.Delta);
        e.Handled = true;
    }

    // True when the click landed on (or inside) a button within the row - the row's own gesture
    // steps aside for those, since PreviewMouseLeftButtonDown tunnels through the row Border before
    // reaching the button and would otherwise mark the event handled before the button ever saw it.
    private static bool IsCardsOwnToggle(ButtonBase button, DependencyObject? card) =>
        card is not null
        && (ReferenceEquals(button.TemplatedParent, card)
            || (button is ToggleButton && button is not CheckBox && button is not RadioButton));

    private static bool IsInsideButton(object? originalSource, DependencyObject? ignoreTogglesOf = null)
    {
        for (var node = originalSource as DependencyObject; node is not null;)
        {
            // The card itself: nothing above it is part of the click.
            if (ignoreTogglesOf is not null && ReferenceEquals(node, ignoreTogglesOf)) return false;

            // The expander's own header toggle - the thing that opens the card - is not a button
            // inside the card. Told apart by being a plain ToggleButton (the card's own buttons are
            // ui:Buttons, its tick a CheckBox) or by belonging to the card's template.
            if (node is ButtonBase button && !IsCardsOwnToggle(button, ignoreTogglesOf)) return true;

            // The visual tree is what the templated parts of a button live in, but a click can
            // report a ContentElement such as a Run as its OriginalSource, and VisualTreeHelper
            // throws on those - the logical tree is the way up from there.
            node = node is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(node)
                : LogicalTreeHelper.GetParent(node);
        }

        return false;
    }

    private void ModRow_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsInsideButton(e.OriginalSource))
        {
            _dragCandidate = null;
            _dragStarted = false;
            return;
        }

        // Picking (OPEN-12 A1): no drag, no details - the row just takes or loses its tick.
        if (IsPickingClick() && (sender as FrameworkElement)?.DataContext is InstalledModCardViewModel picked)
        {
            _dragCandidate = null;
            _dragStarted = false;
            ViewModel.ClickSelect(picked, range: Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
            e.Handled = true;
            return;
        }

        _dragStart = e.GetPosition(null);
        _dragCandidate = (sender as FrameworkElement)?.DataContext as InstalledModCardViewModel;
        _dragStarted = false;

        // Without this, the event goes on to bubble as a plain MouseDown, and WPF's default
        // click-to-focus behavior walks up from this (non-focusable) Border to the nearest
        // focusable ancestor - normally the group ScrollViewer or one of its ItemsControls -
        // and focuses it, which was producing a small scroll jump the instant a row was
        // clicked. We're fully hand-rolling this row's click/drag gesture already (see
        // ModRow_PreviewMouseMove/Up below), so nothing downstream needs that default focus
        // assignment. Paired with Focusable="False" on the ScrollViewer/ItemsControls in XAML.
        e.Handled = true;
    }

    private void ModRow_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragCandidate is null || _dragStarted) return;

        var current = e.GetPosition(null);
        if (Math.Abs(current.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(current.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        // Marks this gesture as a drag rather than clearing _dragCandidate outright, so the
        // ButtonUp handler below can tell "this mouse-down turned into a drag" (skip opening
        // details) apart from "this mouse-down never moved" (a plain click).
        _dragStarted = true;
        if (sender is DependencyObject source)
        {
            // Blocks for the whole drag (DoDragDrop runs its own modal message loop), so this is
            // also the one place guaranteed to run once the gesture is over however it ended -
            // dropped on a group, dropped in the gutter, dropped outside the window, or cancelled
            // with Escape. Stopping the auto-scroll timer here means every other stop path below
            // is just a courtesy, not load-bearing.
            HookDragWheel();
            try
            {
                DragDrop.DoDragDrop(source, _dragCandidate, DragDropEffects.Move);
            }
            finally
            {
                UnhookDragWheel();
                StopDragScroll();
            }
        }
    }

    // Runs on every DragOver the group list sees, which is what keeps the scroll speed tracking the
    // pointer. It only records a step; the actual scrolling is the timer's job, because OLE only
    // raises DragOver while the pointer is moving - a pointer parked in the hot zone would scroll
    // once and then stop dead if the scroll happened here.
    private void GroupsScrollViewer_DragOver(object sender, DragEventArgs e)
    {
        // A drag over the gaps between cards reaches this handler unhandled (the ScrollViewer needs
        // AllowDrop in XAML for that to happen at all). Nothing there is a drop target, so say so
        // rather than leaving the Move cursor showing over dead space.
        if (!e.Handled)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
        }

        var y = e.GetPosition(GroupsScrollViewer).Y;
        var height = GroupsScrollViewer.ViewportHeight;
        if (height <= DragScrollZone * 2)
        {
            _dragScrollStep = 0;
            return;
        }

        _dragScrollStep = y switch
        {
            _ when y < DragScrollZone => -StepFor(y),
            _ when y > height - DragScrollZone => StepFor(height - y),
            _ => 0,
        };

        if (_dragScrollStep != 0) StartDragScroll();

        // Distance is how far the pointer is from the edge it's near, 0 at the edge itself and
        // DragScrollZone at the inner boundary - so a smaller distance means a faster scroll.
        // Clamped because the pointer can sit slightly past the edge (negative distance) while
        // still inside a child element that extends beyond the viewport.
        static double StepFor(double distance)
        {
            var nearness = Math.Clamp(1 - (distance / DragScrollZone), 0, 1);
            return DragScrollMinStep + (nearness * (DragScrollMaxStep - DragScrollMinStep));
        }
    }

    // Zeroes the step rather than stopping the timer outright: DragLeave also fires on every move
    // from one card to the next (the event bubbles up from whichever child the pointer just left),
    // and the DragOver that immediately follows restores the step well inside a single tick, so a
    // brief zero is invisible. Leaving the list entirely produces a DragLeave with no DragOver
    // after it, which parks the timer at zero until the pointer comes back or the drag ends.
    private void GroupsScrollViewer_DragLeave(object sender, DragEventArgs e) => _dragScrollStep = 0;

    private void GroupsScrollViewer_Drop(object sender, DragEventArgs e) => StopDragScroll();

    private void StartDragScroll()
    {
        // DispatcherPriority.Normal, not Input or below: DoDragDrop's modal loop pumps messages
        // itself, and lower-priority dispatcher work is the first thing to get starved while it
        // does. The timer's own constructor starts it, so the Start() below is only doing anything
        // on subsequent drags.
        _dragScrollTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Normal, DragScroll_Tick, Dispatcher);
        _dragScrollTimer.Start();
    }

    private void StopDragScroll()
    {
        _dragScrollTimer?.Stop();
        _dragScrollStep = 0;
    }

    private void DragScroll_Tick(object? sender, EventArgs e)
    {
        if (_dragScrollStep == 0) return;
        GroupsScrollViewer.ScrollToVerticalOffset(GroupsScrollViewer.VerticalOffset + _dragScrollStep);
    }

    //
    // Lets the wheel scroll the group list while a mod is being dragged, so reaching an off-screen
    // group is a flick of the wheel rather than a wait on the edge auto-scroll above.
    //
    // This has to go in at the raw window-message level: DoDragDrop runs its own modal message loop
    // for the whole drag, and WPF's input manager routes nothing through the element tree while it
    // does - so neither Page_PreviewMouseWheel nor any other MouseWheel handler fires. The loop
    // does still dispatch the messages it doesn't consume itself (it only takes mouse-move, the
    // mouse buttons and the modifier keys), and WM_MOUSEWHEEL goes to the focused window, which is
    // ours - so it arrives at the window procedure, where a plain HwndSource hook can see it. No
    // P/Invoke needed, and nothing is left installed: the hook goes on immediately before
    // DoDragDrop and comes off in its finally.
    //
    private void HookDragWheel()
    {
        _dragWheelSource = PresentationSource.FromVisual(this) as HwndSource;
        _dragWheelSource?.AddHook(DragWheelHook);
    }

    private void UnhookDragWheel()
    {
        _dragWheelSource?.RemoveHook(DragWheelHook);
        _dragWheelSource = null;
    }

    private IntPtr DragWheelHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WmMouseWheel) return IntPtr.Zero;

        if ((wParam.ToInt64() & MkControl) != 0)
        {
            handled = true;
            return IntPtr.Zero;
        }

        // wParam's high word is the wheel delta, signed, in multiples of WHEEL_DELTA (120) and
        // positive away from the user - the same units and sign as MouseWheelEventArgs.Delta, so
        // this scrolls by exactly what Page_PreviewMouseWheel would have outside a drag.
        var delta = (short)((wParam.ToInt64() >> 16) & 0xFFFF);
        GroupsScrollViewer.ScrollToVerticalOffset(GroupsScrollViewer.VerticalOffset - delta);

        handled = true;
        return IntPtr.Zero;
    }

    // Opens the update dialog for a group-view row that was clicked rather than dragged - the same
    // dialog the "Details and versions" button opens for a card. DoDragDrop below runs its
    // own modal loop and swallows the mouse-up that ends a real drag, so in practice this only ever
    // fires for a genuine click; the _dragStarted check is the belt-and-braces guard against it.
    private async void ModRow_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var mod = _dragCandidate;
        var wasDrag = _dragStarted;
        _dragCandidate = null;
        _dragStarted = false;

        if (wasDrag || mod is null) return;
        if ((sender as FrameworkElement)?.DataContext as InstalledModCardViewModel != mod) return;

        await ViewModel.ShowDetailsCommand.ExecuteAsync(mod);
    }

    private void Section_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(typeof(InstalledModCardViewModel)) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void Section_Drop(object sender, DragEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ModGroupSectionViewModel section }) return;
        if (e.Data.GetData(typeof(InstalledModCardViewModel)) is not InstalledModCardViewModel mod) return;

        ViewModel.MoveModToGroup(mod, section.GroupId);
        e.Handled = true;
    }

    private void RenameTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ModGroupSectionViewModel section }) return;

        if (e.Key == Key.Enter)
        {
            ViewModel.CommitRenameCommand.Execute(section);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            ViewModel.CancelRenameCommand.Execute(section);
            e.Handled = true;
        }
    }

    // Also commits on losing focus by any other means (clicking elsewhere, tabbing away) - but only
    // while still actually editing, so the extra commit the Enter path's own visibility change can
    // trigger (the TextBox collapses and loses focus as a side effect) is skipped rather than firing
    // a harmless-but-redundant second save.
    private void RenameTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ModGroupSectionViewModel { IsEditing: true } section }) return;
        ViewModel.CommitRenameCommand.Execute(section);
    }
}
