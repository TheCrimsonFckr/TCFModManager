using TCFModManager.App.Localization;
using TCFModManager.Core.Services;

namespace TCFModManager.App.Services;

//
// How one planned change is named wherever a list of them is shown in a sentence - the Mod lists
// preview, the Play page check and a machine's card on the Server map - so the three read alike.
//
// A change that moves a version carries both ends of it: "SAIN (3.0.0 → 3.1.2)". A name alone says
// something differs; the versions say what, which is the question a player about to join is asking.
//
public static class ModListActionWording
{
    public static string Named(ModListAction action) =>
        MovesVersion(action)
            ? LocalizationService.Text(Strings.ModLists_ChangeVersionPairFormat,
                action.Name,
                action.InstalledVersion ?? Strings.Common_Unknown,
                action.TargetVersion ?? Strings.ModLists_ActionNewestPublished)
            : action.Name;

    public const string DisabledGlyph = "PlugDisconnected24";

    public static bool RemovedHere(ModListAction action) =>
        action is { Kind: ModListActionKind.Install, ModId: { } id } && AppServices.UninstalledMods.Contains(id, action.IsAddon);

    public static (string Status, string Tone, string Icon) Status(ModListAction action, bool removedHere = false) => action.Kind switch
    {
        ModListActionKind.Install when removedHere =>
            (Strings.ModLists_StatusRemoved, "Neutral", ModStatusDisplay.Glyph(ModStatus.Removed)),
        ModListActionKind.Install =>
            (Strings.ModLists_StatusMissing, "Bad", ModStatusDisplay.Glyph(ModStatus.NotInstalled)),
        ModListActionKind.Update when action.IsRepair =>
            (Strings.ModLists_StatusHalfInstalled, "Warn", "ErrorCircle24"),
        ModListActionKind.Update =>
            (VersionMove(action), "Warn", ModStatusDisplay.Glyph(ModStatus.UpdateAvailable)),
        ModListActionKind.Enable when action.NeedsUpdateAfterEnable && !action.IsRepair =>
            (LocalizationService.Text(Strings.ModLists_StatusDisabledMovingFormat, VersionMove(action)), "Disabled", DisabledGlyph),
        ModListActionKind.Enable => (Strings.ModLists_StatusDisabled, "Disabled", DisabledGlyph),
        ModListActionKind.Disable => (Strings.ModLists_StatusWillDisable, "Neutral", DisabledGlyph),
        ModListActionKind.Pinned => (Strings.ModLists_StatusPinned, "Neutral", "Pin24"),
        ModListActionKind.Manual =>
            (Strings.ModLists_StatusGetByHand, "Neutral", ModStatusDisplay.Glyph(ModStatus.NoCompatibleVersion)),
        _ when action.ListIsBehind => (Strings.ModLists_StatusNewerHere, "Warn", ModStatusDisplay.Glyph(ModStatus.Installed)),
        _ => (Strings.ModLists_StatusAlreadyRight, "Good", ModStatusDisplay.Glyph(ModStatus.Installed)),
    };

    public static string VersionMove(ModListAction action) =>
        LocalizationService.Text(Strings.ModLists_StatusVersionFormat,
            action.InstalledVersion ?? Strings.Common_Unknown,
            action.TargetVersion ?? Strings.ModLists_ActionNewestPublished);

    public static bool MovesVersion(ModListAction action) =>
        !action.IsRepair
        && (action.Kind == ModListActionKind.Update
            || (action.Kind == ModListActionKind.Enable && action.NeedsUpdateAfterEnable));
}
