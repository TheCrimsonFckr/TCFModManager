using System.Windows;
using TCFModManager.App.Localization;
using TCFModManager.App.Services;
using TCFModManager.Core.Services;

namespace TCFModManager.App.ViewModels;

public partial class ModListsViewModel
{
    private void HookFollow() =>
        WeakEventManager<ModListFollower, ModListsFollowedEventArgs>.AddHandler(
            AppServices.ListFollower, nameof(ModListFollower.Followed), OnListsFollowed);

    //
    // OPEN-87 B-Q5: own lists moved with an install. The rows are read again for their new revisions;
    // unsaved edits on the open list are kept, with the same moves made in them, and the status line
    // names what moved in the list on show.
    //
    private void OnListsFollowed(object? sender, ModListsFollowedEventArgs e)
    {
        var shown = Selected is { } row ? e.Lists.FirstOrDefault(l => l.Id == row.Id) : null;

        if (HasUnsavedChanges)
        {
            var buffer = Entries.Select(x => x.Entry).ToList();
            var unsaved = UnsavedCount;

            Refresh();

            if (shown is not null) buffer = [.. ModListFollow.Apply(buffer, e.Moves, DateTimeOffset.UtcNow).Entries];

            Entries.Clear();
            foreach (var entry in buffer) Entries.Add(Row(entry));
            UnsavedCount = unsaved;
            Notify();
            UpdatePlacement();
        }
        else
        {
            Refresh();
        }

        if (shown is null) return;

        var named = string.Join(Strings.Common_ListSeparator, shown.Changes.Take(5).Select(c => c.Added
            ? Text(Strings.ModLists_FollowAddedEntryFormat, c.Name, c.To)
            : Text(Strings.ModLists_VersionChangeEntryFormat, c.Name, c.From ?? Strings.ModLists_VersionUnlocked, c.To)));

        var rest = shown.Changes.Count > 5 ? Text(Strings.ModLists_AndMoreFormat, shown.Changes.Count - 5) : string.Empty;

        StatusMessage = Text(
            shown.Served ? Strings.ModLists_FollowedServedFormat : Strings.ModLists_FollowedFormat,
            shown.Name, shown.Revision, named + rest);
    }
}
