using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using TCFModManager.App.Localization;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;

namespace TCFModManager.App.ViewModels;

// One followed mod or addon in Options.
public sealed class FollowedModRow(FollowedMod followed)
{
    public int Id { get; } = followed.Id;

    public bool IsAddon { get; } = followed.IsAddon;

    public string Name { get; } = followed.Name ?? followed.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public bool IsGone { get; } = followed.Gone;

    public bool CanOpen => !IsGone;

    public string Detail =>
        IsGone ? Strings.FollowedMods_Gone
        : followed.LastSeenVersion is { Length: > 0 } version
            ? LocalizationService.Text(IsAddon ? Strings.FollowedMods_AddonNewestFormat : Strings.FollowedMods_ModNewestFormat, version)
            : IsAddon ? Strings.FollowedMods_AddonNoRelease : Strings.FollowedMods_ModNoRelease;
}

//
// OPEN-87 Part D: the mods and addons the user follows, listed on the Options page - each opens in
// the app or is unfollowed there; one gone from sp-mod says so and can only be unfollowed (D-Q9).
//
public sealed partial class FollowedModsViewModel : LocalizedViewModel
{
    public ObservableCollection<FollowedModRow> Mods { get; } = [];

    public bool IsEmpty => Mods.Count == 0;

    public string Summary => LocalizationService.Text(Strings.FollowedMods_SummaryFormat, Mods.Count);

    public FollowedModsViewModel()
    {
        AppServices.FollowedMods.Changed += (_, _) => Refresh();
        Refresh();
    }

    public void Refresh()
    {
        Mods.Clear();
        foreach (var followed in AppServices.FollowedMods.All.OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase))
            Mods.Add(new FollowedModRow(followed));

        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(Summary));
    }

    protected internal override void RefreshText()
    {
        base.RefreshText();
        Refresh();
    }

    [RelayCommand]
    private async Task OpenAsync(FollowedModRow? row)
    {
        if (row is null || row.IsGone) return;

        try
        {
            await AppServices.Browse.OpenFromLinkAsync(row.IsAddon, row.Id);
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or Core.SpModApi.SpModApiException)
        {
            AppLog.Warn("Following", $"couldn't open {row.Name} ({row.Id}): {ex.Message}");
        }
    }

    [RelayCommand]
    private void Unfollow(FollowedModRow? row)
    {
        if (row is not null) AppServices.FollowedMods.Set(row.Id, row.IsAddon, row.Name, follow: false);
    }
}
