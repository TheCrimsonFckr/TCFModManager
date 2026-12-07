using TCFModManager.App.Localization;
using TCFModManager.App.Services;
using TCFModManager.App.Views;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;

namespace TCFModManager.App.ViewModels;

//
// The card menu's Add to list (Chris, 2026-12-07): own lists, the installed version locked in, ticked
// where every target is already on the list and clicked again to take them off. The list goes up one
// revision, and the list this machine serves is served again at once.
//
public partial class InstalledViewModel
{
    public static IReadOnlyList<ModList> ListsForMenu() =>
        [.. AppServices.ModLists.Load().Lists
            .Where(l => l is { IsEditable: true, IsSnapshot: false })
            .OrderBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase)];

    public static bool AllOnList(ModList list, IReadOnlyList<InstalledModCardViewModel> mods) =>
        mods.Count > 0 && mods.All(m => ModListMembership.EntriesNaming(list, ModListCandidates.From(m)).Count > 0);

    public void ToggleOnList(IReadOnlyList<InstalledModCardViewModel> mods, Guid listId)
    {
        if (mods.Count == 0 || AppServices.ModLists.Find(listId) is not { IsEditable: true, IsSnapshot: false } list) return;

        var candidates = mods.Select(ModListCandidates.From).ToList();
        var names = TextLists.Join([.. mods.Select(m => m.DisplayTitle)]);
        var takingOff = AllOnList(list, mods);

        IEnumerable<ModListEntry> entries;
        if (takingOff)
        {
            var going = candidates.SelectMany(c => ModListMembership.EntriesNaming(list, c)).ToHashSet();
            entries = list.Entries.Where(e => !going.Contains(e));
        }
        else
        {
            var missing = candidates.Where(c => ModListMembership.EntriesNaming(list, c).Count == 0);
            entries = ModListEntries.Sorted(list.Entries.Concat(ModListService.EntriesFor(missing)));
        }

        AppServices.ModLists.ReplaceEntries(list.Id, entries);
        var bumped = AppServices.ModLists.BumpRevision(list.Id) ?? list;
        var served = AppServices.ModLists.GetPublished()?.Id == list.Id && ModListFollower.Republish(bumped);

        AppLog.Info("ModLists", $"\"{list.Name}\" revision {bumped.Revision}{(served ? ", served again" : "")}: {(takingOff ? "took off" : "added")} {string.Join(", ", mods.Select(m => m.DisplayTitle))}");

        StatusMessage = (takingOff, served) switch
        {
            (true, true) => Text(Strings.Installed_TakenOffServedListFormat, names, list.Name, bumped.Revision),
            (true, false) => Text(Strings.Installed_TakenOffListFormat, names, list.Name, bumped.Revision),
            (false, true) => Text(Strings.Installed_AddedToServedListFormat, names, list.Name, bumped.Revision),
            _ => Text(Strings.Installed_AddedToListFormat, names, list.Name, bumped.Revision),
        };

        ApplyListMembership(_all);
    }

    public void AddToNewList(IReadOnlyList<InstalledModCardViewModel> mods)
    {
        if (mods.Count == 0 || ModListNameWindow.AskForEmpty() is not { } name) return;

        var list = AppServices.ModListWorkflow.CreateEmpty(name);
        ToggleOnList(mods, list.Id);
    }
}
