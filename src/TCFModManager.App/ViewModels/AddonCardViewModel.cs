using System.ComponentModel;
using TCFModManager.App.Localization;
using TCFModManager.App.Services;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;

namespace TCFModManager.App.ViewModels;

// OPEN-89 D2: an addon's own card on Browse, installing through AddonRowViewModel as the addon
// dialog does. Properties named like ModCardViewModel's feed the card layout fields (D3).
public sealed class AddonCardViewModel : BrowseCardViewModel
{
    private static string Text(string format, params object?[] values) =>
        LocalizationService.Text(format, values);

    public AddonCardViewModel(Addon addon, Mod? parent, string? parentInstalledVersion, InstalledModRecord? record)
    {
        Addon = addon;
        Parent = parent;
        Row = new AddonRowViewModel(addon, parent?.Name, parentInstalledVersion, record, parent?.Versions);
        Row.PropertyChanged += OnRowChanged;
    }

    public Addon Addon { get; }

    // Null for a detached addon, or one whose mod isn't in the catalog (D6).
    public Mod? Parent { get; }

    public AddonRowViewModel Row { get; }

    public override ListingKey Key => ListingKey.Addon(Addon.Id);

    public string Name => Row.Name;
    public string? Teaser => Addon.Teaser;
    public string? Thumbnail => Row.Thumbnail;
    public int? Downloads => Addon.Downloads;
    public int? Endorsements => Addon.EndorsementsCount is > 0 ? Addon.EndorsementsCount : null;
    public int? Favourites => null;
    public string? Author => Addon.Owner?.Name;
    public string? Guid => null;
    public Mod? Mod => null;
    public string? CategoryTag => null;
    public bool IsFikaCompatible => false;
    public bool ContainsAds => Addon.ContainsAds == true;
    public bool HasAddons => false;
    public string? AddonBadgeText => null;
    public string? MatchedAddonsText => null;
    public string? SptVersionDisplay => null;
    public string? SptVersionTooltip => null;
    public bool HasSptPills => false;
    public bool ShowsSptText => false;
    public string? DisplayReleaseVersion => Row.Versions.FirstOrDefault()?.VersionText;
    public string? AlternateCompatibleVersionNote => null;
    public bool IsPinned => false;

    public bool IsDetachedAddon => Parent is null;

    public string? AddonForName => Parent?.Name;

    public string? AddonForText => Parent is null ? Strings.Browse_AddonDetached : Text(Strings.Browse_AddonForFormat, Parent.Name);

    public string? PreviewThumbnail => Thumbnail;
    public string? PreviewTitle => Name;
    public string? PreviewAuthor => Author;
    public string? PreviewTeaser => string.IsNullOrWhiteSpace(Teaser) ? null : Teaser;
    public int? PreviewDownloads => Downloads;
    public string? PreviewSpt => AddonForText;

    public bool IsInstalled => Row.IsInstalled;

    // A version newer than the installed one fits the installed mod. Versions are newest first.
    public bool UpdateAvailable
    {
        get
        {
            var installed = Row.Versions.ToList().FindIndex(v => v.IsInstalled);
            return installed > 0 && Row.Versions.Take(installed).Any(v => v.IsCompatible != false);
        }
    }

    public ModStatus Status => (IsInstalled, UpdateAvailable) switch
    {
        (true, true) => ModStatus.UpdateAvailable,
        (true, false) => ModStatus.Installed,
        _ when Parent is not null && Row.Versions.Count > 0 && Row.Versions.All(v => v.IsCompatible == false) => ModStatus.NoCompatibleVersion,
        _ => ModStatus.NotInstalled,
    };

    public bool ShowsStatus => Status != ModStatus.NotInstalled;

    public string StatusGlyph => ModStatusDisplay.Glyph(Status);

    public string StatusTooltip => ModStatusWording.Tooltip(Status);

    public string InstallToolTip => Row.BlockedReason ?? (UpdateAvailable
        ? AppServices.ModPageGate.UpdateToolTip
        : IsInstalled ? AppServices.ModPageGate.RedownloadToolTip : AppServices.ModPageGate.InstallToolTip);

    public bool IsIgnored => AppServices.Ignored.IsIgnored(Addon.Id, isAddon: true);

    public bool IsFollowed => AppServices.FollowedMods.IsFollowing(Addon.Id, isAddon: true);

    public bool IsAuthorFollowed => AppServices.Followed.IsByFollowed(Addon);

    public override void RefreshFollowed()
    {
        OnPropertyChanged(nameof(IsFollowed));
        OnPropertyChanged(nameof(IsAuthorFollowed));
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AddonRowViewModel.StatusMessage) && Row.StatusMessage is { } message)
            AppServices.Browse.StatusMessage = message;
    }
}
