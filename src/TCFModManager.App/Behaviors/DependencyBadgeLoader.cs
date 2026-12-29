using System.Windows;
using System.Windows.Threading;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;

namespace TCFModManager.App.Behaviors;

// 
// Attached behavior that shows/hides a badge based on whether a mod's latest version has any
// dependencies, asked for in batches (DependencyFlagLookup) and cached on disk between launches.
// 
// 
// The badge is Collapsed when a mod has no dependencies, so anything beside it on the row starts at
// the left edge rather than after a badge-shaped gap. The row's height is held open by a
// zero-width hidden badge in the markup instead, so cards still don't reflow as answers arrive.
// 
public static class DependencyBadgeLoader
{
    private static readonly DependencyFlagLookup Lookup = new(AppServices.SpModApi, SptVersionToAskForAsync);

    private static readonly DependencyFlagStore Store = new();

    // Cache of "does this mod's latest version have dependencies", keyed by mod id, seeded from
    // disk on first use. Only touched from the UI thread.
    private static Dictionary<int, DependencyFlagStore.Entry>? _cache;

    private static Dictionary<int, DependencyFlagStore.Entry> Cache => _cache ??= Store.Load();

    private static DispatcherTimer? _saveTimer;

    private static bool _dirty;

    public static readonly DependencyProperty ModProperty = DependencyProperty.RegisterAttached(
        "Mod", typeof(Mod), typeof(DependencyBadgeLoader), new PropertyMetadata(null, OnModChanged));

    public static void SetMod(DependencyObject element, Mod? value) => element.SetValue(ModProperty, value);

    public static Mod? GetMod(DependencyObject element) => (Mod?)element.GetValue(ModProperty);

    // Writes any pending flags to disk immediately. Called on app exit so a close right
    // after a page load doesn't lose that page's results.
    public static void Flush()
    {
        _saveTimer?.Stop();
        if (!_dirty || _cache is null) return;

        _dirty = false;
        Store.Save(_cache);
    }

    private static void OnModChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element) return;

        element.Visibility = Visibility.Collapsed;
        if (e.NewValue is not Mod mod) return;

        if (TryGetFresh(mod, out var hasDependencies))
        {
            element.Visibility = hasDependencies ? Visibility.Visible : Visibility.Collapsed;
            return;
        }

        _ = LoadAsync(element, mod);
    }

    //
    // What this app currently knows about a mod's dependencies, for the Browse filter: true or
    // false when a fresh answer is cached, null when the mod hasn't been checked yet.
    //
    // Answers arrive as you browse, so this is deliberately partial. The filter says so rather than
    // pretending a mod with no answer yet has no dependencies.
    //
    public static bool? KnownHasDependencies(Mod mod) =>
        TryGetFresh(mod, out var hasDependencies) ? hasDependencies : null;

    // A cached answer counts only while it's at least as new as the mod itself - a mod
    // that has published a version since we last looked may have gained or dropped dependencies.
    private static bool TryGetFresh(Mod mod, out bool hasDependencies)
    {
        hasDependencies = false;
        if (!Cache.TryGetValue(mod.Id, out var entry) || !entry.HoldsFor(mod)) return false;

        hasDependencies = entry.HasDependencies;
        return true;
    }

    private static async Task LoadAsync(UIElement element, Mod mod)
    {
        // No answer isn't "no": the badge stays hidden and the mod is asked about next time.
        if (await Lookup.AskAsync(mod) is not { } hasDependencies) return;

        Remember(mod, hasDependencies);
        if (ReferenceEquals(GetMod(element), mod)) element.Visibility = hasDependencies ? Visibility.Visible : Visibility.Collapsed;
    }

    private static async Task<string?> SptVersionToAskForAsync()
    {
        if (AppServices.SptCatalog.Releases.Count == 0) await AppServices.SptCatalog.EnsureLoadedAsync().ConfigureAwait(false);

        return DependencyFlagLookup.PublishedSpt(AppServices.SptEnvironment.InstalledVersion, AppServices.SptCatalog.Releases);
    }

    private static void Remember(Mod mod, bool hasDependencies)
    {
        Cache[mod.Id] = DependencyFlagStore.Entry.For(mod, hasDependencies);
        _dirty = true;
        ScheduleSave();
    }

    // Coalesces the writes from a whole page of cards into one file write a second after
    // the last card resolves.
    private static void ScheduleSave()
    {
        if (_saveTimer is null)
        {
            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _saveTimer.Tick += (_, _) =>
            {
                _saveTimer!.Stop();
                if (!_dirty || _cache is null) return;

                _dirty = false;
                var snapshot = new Dictionary<int, DependencyFlagStore.Entry>(_cache);
                _ = Task.Run(() => Store.Save(snapshot));
            };
        }

        _saveTimer.Stop();
        _saveTimer.Start();
    }
}
