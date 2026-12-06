using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.Input;
using TCFModManager.App.Localization;
using TCFModManager.App.Services;
using TCFModManager.Core.Services;

namespace TCFModManager.App.ViewModels;

public partial class InstalledViewModel
{
    /// <summary>Opens the mod details/update dialog for whichever card was clicked. Routed through
    /// AppServices.ModUpdateOverlay since only MainWindow owns the dialog presenter. Always rescans once
    /// the dialog closes, staying on the current page.</summary>
    [RelayCommand]
    private async Task ShowDetailsAsync(InstalledModCardViewModel? mod)
    {
        if (mod is null) return;
        if (AppServices.ModUpdateOverlay.ShowAsync is not { } show) return;

        var inList = ViewMode == InstalledViewMode.List;
        bool OnCard(string key) => inList ? CardLayout.ListHas(key) : CardLayout.Has(key);

        var buttons = new DetailsCardButtons
        {
            Folders = !OnCard(CardLayoutFields.FolderButtons),
            Pin = !OnCard(CardLayoutFields.PinButton),
            Remove = !OnCard(CardLayoutFields.RemoveButton),
            OpenFolder = OpenModFolder,
            TogglePin = TogglePin,
        };

        // Only when the dialog actually did something. A rescan re-reads the whole install and
        // replaces every card, which visibly rebuilds the page - not something opening a mod to
        // read its changelog should cause.
        var changed = await show(mod, AddonCardsOf(mod), buttons);

        if (buttons.RemoveRequested)
        {
            await RemoveAsync(mod);
            if (changed) await ScanAsync();
            return;
        }

        if (changed) await ScanAsync();
    }

    //
    // Opens a mod's folder in Explorer. The path comes from the card rather than being rebuilt
    // here, so it is the folder the scan actually found - including the disabled location, if the
    // mod is currently disabled.
    //
    [RelayCommand]
    private void OpenModFolder(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;

        // Checked rather than assumed: a folder removed or renamed outside the app since the last
        // scan would otherwise open an Explorer error the user has to dismiss.
        if (!Directory.Exists(path))
        {
            StatusMessage = Text(Strings.Installed_FolderGoneFormat, path);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLog.Warn("Installed", $"couldn't open {path}: {ex.Message}");
            StatusMessage = Strings.Common_FolderOpenFailed;
        }
    }

    // ---- OPEN-12 A5: the right-click menu's actions that have no command of their own ------------

    // View mod page: the matched sp-mod listing (or addon), when there is one.
    // OPEN-12 A4: the author's page, from the name on a card or List row, or the right-click menu.
    [RelayCommand]
    private void OpenAuthor(InstalledModCardViewModel? mod)
    {
        if (mod?.AuthorId is { } id) AppNavigation.ShowAuthor(id, mod.Author);
    }

    // OPEN-12 A4 (R23): Follow / Unfollow the author, from the right-click menu.
    [RelayCommand]
    private void ToggleFollowAuthor(InstalledModCardViewModel? mod)
    {
        if (mod?.AuthorId is { } id) AppServices.Followed.Toggle(id, mod.Author);
    }

    // OPEN-87 Part D: Follow / Unfollow the mod or addon itself, from the right-click menu.
    [RelayCommand]
    private void ToggleFollowMod(InstalledModCardViewModel? mod)
    {
        if (mod?.ModId is not { } id) return;

        var following = AppServices.FollowedMods.IsFollowing(id, mod.IsAddon);
        var unignored = AppServices.FollowedMods.Set(id, mod.IsAddon, mod.DisplayTitle, !following, NewestNow(id, mod.IsAddon));

        StatusMessage = following
            ? Text(Strings.Follow_UnfollowedFormat, mod.DisplayTitle)
            : Text(Strings.Follow_FollowedFormat, mod.DisplayTitle, Strings.Filter_More, Strings.Filter_FollowedMods);
        if (unignored) StatusMessage = string.Join(Strings.Common_SentenceSeparator, StatusMessage, Text(Strings.Follow_AlsoUnignoredFormat, mod.DisplayTitle));
    }

    private static string? NewestNow(int id, bool isAddon) => isAddon
        ? AppServices.Addons.ById(id) is { } addon ? FollowedModAnnouncer.NewestFor(addon) : null
        : AppServices.ModCache.AllMods.FirstOrDefault(m => m.Id == id) is { } listing
            ? FollowedModAnnouncer.NewestFor(listing, AppServices.SptEnvironment.InstalledVersion)
            : null;

    private static HashSet<int> ModsByFollowedAuthors() =>
        AppServices.Followed.All.Count == 0
            ? []
            : AppServices.ModCache.AllMods.Where(AppServices.Followed.IsByFollowed).Select(m => m.Id).ToHashSet();

    public static string? ModPageUrl(InstalledModCardViewModel mod) =>
        mod.ModId is not { } id
            ? null
            : mod.IsAddon
                ? AppServices.Addons.AllAddons.FirstOrDefault(a => a.Id == id)?.DetailUrl
                : AppServices.ModCache.AllMods.FirstOrDefault(m => m.Id == id)?.DetailUrl;

    [RelayCommand]
    private void OpenModPage(InstalledModCardViewModel? mod)
    {
        if (mod is null || ModPageUrl(mod) is not { } url) return;

        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLog.Warn("Installed", $"couldn't open {url}: {ex.Message}");
        }
    }
}
