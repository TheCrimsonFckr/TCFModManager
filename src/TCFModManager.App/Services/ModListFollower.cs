using System.IO;
using TCFModManager.App.Localization;
using TCFModManager.App.ViewModels;
using TCFModManager.Core.Models;
using TCFModManager.Core.ServerMap;
using TCFModManager.Core.Services;

namespace TCFModManager.App.Services;

// One own list a queue run moved: its new revision, whether it went out to the Server Map again, and what changed.
public sealed record FollowedList(Guid Id, string Name, int Revision, bool Served, IReadOnlyList<ModListFollowChange> Changes);

public sealed class ModListsFollowedEventArgs(IReadOnlyList<FollowedList> lists, IReadOnlyList<ModListMove> moves) : EventArgs
{
    public IReadOnlyList<FollowedList> Lists { get; } = lists;

    public IReadOnlyList<ModListMove> Moves { get; } = moves;
}

//
// OPEN-87 Part B: own mod lists following what the queue installs. Each install that moves a mod
// forward is noted (B-Q2); when the queue empties, every own list that names one of those mods moves
// with it, is saved, goes up one revision (B-Q3) and, if it is the list this machine serves, is
// written out to the Server Map again (B-Q4). Each card whose mod moved a list says which (B-Q9).
//
public sealed class ModListFollower
{
    private readonly List<(DownloadQueueItemViewModel Item, ModListMove Move)> _pending = [];

    public event EventHandler<ModListsFollowedEventArgs>? Followed;

    public void Note(DownloadQueueItemViewModel item, string? previousVersion, InstalledModRecord record)
    {
        if (!ModListFollow.IsForward(previousVersion, record.Version)) return;

        (int, bool)? parent = item.DependencyOf is { } of ? (of.Target.Id, of.Target.IsAddon) : null;

        _pending.Add((item, new ModListMove(
            record.ModId, record.IsAddon, record.Name, record.VersionId, record.Version, record.Guid, record.Folders, parent)));
    }

    public void QueueEmptied()
    {
        if (_pending.Count == 0) return;

        var pending = _pending.ToList();
        _pending.Clear();

        if (!new SettingsService().Load().ListsFollowUpdates) return;

        try
        {
            Follow(pending);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("ModLists", $"couldn't move mod lists with the installs: {ex.Message}");
        }
    }

    private void Follow(List<(DownloadQueueItemViewModel Item, ModListMove Move)> pending)
    {
        var moves = pending.Select(p => p.Move).ToList();
        var store = AppServices.ModLists;
        var data = store.Load();
        var now = DateTimeOffset.UtcNow;
        var followed = new List<FollowedList>();

        foreach (var list in data.Lists.Where(l => l.IsEditable && !l.IsSnapshot))
        {
            var result = ModListFollow.Apply(list.Entries, moves, now);
            if (!result.ChangedAnything) continue;

            store.ReplaceEntries(list.Id, result.Entries);
            var bumped = store.BumpRevision(list.Id) ?? list;
            var served = data.PublishedListId == list.Id && Republish(bumped);

            followed.Add(new FollowedList(list.Id, list.Name, bumped.Revision, served, result.Changes));

            AppLog.Info("ModLists", $"\"{list.Name}\" followed the installs to revision {bumped.Revision}{(served ? ", served again" : "")}: " +
                string.Join(", ", result.Changes.Select(c => c.Added ? $"{c.Name} {c.To} added" : $"{c.Name} {c.From} -> {c.To}")));
        }

        if (followed.Count == 0) return;

        foreach (var (item, move) in pending)
        {
            var lists = followed
                .Where(l => l.Changes.Any(c => c.ModId == move.ModId && c.IsAddon == move.IsAddon))
                .ToList();
            if (lists.Count == 0) continue;

            item.StatusMessage = string.Join(Strings.Common_SentenceSeparator, item.StatusMessage, CardLine(lists));
        }

        Followed?.Invoke(this, new ModListsFollowedEventArgs(followed, moves));
    }

    private static string CardLine(IReadOnlyList<FollowedList> lists)
    {
        var named = string.Join(Strings.Common_ListSeparator, lists.Select(l => LocalizationService.Text(
            l.Served ? Strings.Downloads_ListServedRevisionFormat : Strings.Downloads_ListRevisionFormat, l.Name, l.Revision)));

        return Strings.Downloads_AlsoInLists(lists.Count, lists.Count, named);
    }

    internal static bool Republish(ModList list)
    {
        var installPath = new SettingsService().Load().SptInstallPath;
        if (!ServerMapConfigFolder.TryFind(installPath, out var directory)) return false;

        if (!list.ConfigsOff && list.HasConfigs && !ListConfigCapture.FitsList(list.Entries))
        {
            AppLog.Warn("ModLists", $"\"{list.Name}\" revision {list.Revision} not served again: its configs are over the size a list may carry");
            return false;
        }

        ModListFile.Save(list, Path.Combine(directory, ModListsViewModel.PublishedFileName));
        return true;
    }
}
