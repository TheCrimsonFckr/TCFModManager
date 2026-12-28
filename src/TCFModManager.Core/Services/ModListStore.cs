using System.Text.Json;
using System.Text.Json.Serialization;
using TCFModManager.Core.Models;

namespace TCFModManager.Core.Services;

//
// Loads/saves ModListData as JSON under <app folder>\Data\modLists.json - every mod list this
// install holds and which one is currently applied.
//
// Nothing here touches the game folder. A list is a description of a set of mods; turning one into
// files on disk is the apply engine's job, and reading which mods are installed is the scanner's.
// A corrupt or hand-edited file is replaced by its newest good backup, or falls back to an empty set
// when there is none (see DamagedFiles).
//
public sealed class ModListStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    //
    // The shape this store writes. Bumped when a load has to change what is already on disk, which
    // so far has happened once: entries scoped Client were written before a headless was a machine
    // a list could name, and have to be widened to reach one. See Normalise.
    //
    public const int SchemaVersion = 1;

    private readonly JsonFile<ModListData> _file;

    public ModListStore(string? filePath = null) =>
        _file = new JsonFile<ModListData>(
            filePath ?? Path.Combine(AppPaths.DataDirectory, "modLists.json"), Options, keepBackups: true);

    public string FilePath => _file.FilePath;

    public event Action<ModListData>? Saved;

    public ModListData Load()
    {
        if (_file.Read() is not { } data) return new ModListData { SchemaVersion = SchemaVersion };

        var storedVersion = data.SchemaVersion;

        data = Normalise(data);

        //
        // Written back on the spot, unlike the snapshot tidy-up above it, because the headless
        // widening is NOT idempotent: it turns Client into Client|Headless, and Client is also
        // exactly what an operator picks when they mean "players only, not the headless".
        // Re-running it on every load would undo that choice every time the app started. The
        // version stamp is what makes it run once and never again.
        //
        // A failed write is not a failed load - the data in hand is right either way, and the
        // migration simply gets another go next time.
        //
        if (storedVersion < SchemaVersion)
        {
            try
            {
                Save(data);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        return data;
    }

    //
    // Snapshots used to be ordinary lists, so a file written before the single slot existed can
    // hold a pile of them - one per apply, each named after the last ("Before Before Before ...").
    // They come out of Lists here: the newest fills the slot if it is empty, and the rest go, since
    // an undo point from three applies ago describes an install that no longer exists.
    //
    // Costs one pass over a handful of entries and does nothing at all once a file has been written
    // by this version, so it stays rather than being a migration to remember to delete.
    //
    private static ModListData Normalise(ModListData data)
    {
        WidenForHeadless(data);
        TidyProfileLinks(data);

        var snapshots = data.Lists.Where(l => l.IsSnapshot).OrderByDescending(l => l.UpdatedAt).ToList();
        if (snapshots.Count == 0) return data;

        data.Lists.RemoveAll(l => l.IsSnapshot);
        data.Snapshot ??= snapshots[0];

        if (data.ActiveListId is { } active && data.Lists.All(l => l.Id != active)) data.ActiveListId = null;

        return data;
    }

    //
    // Every entry scoped Client in a file written before the headless existed becomes
    // Client|Headless.
    //
    // Back then Client meant "not the server", because those were the only two machines the format
    // could describe. Read literally now it means "players, and not the headless" - so an operator's
    // own published list would stop delivering SAIN and the bot mods to the machine actually hosting
    // the raid, on the strength of a distinction its author never made.
    //
    // Runs once, gated on the file's stored SchemaVersion, because Client is a value the operator
    // can now choose deliberately and this would keep overwriting it.
    //
    private static void WidenForHeadless(ModListData data)
    {
        if (data.SchemaVersion >= SchemaVersion) return;

        foreach (var list in data.Lists.Append(data.Snapshot).OfType<ModList>())
        {
            for (var i = 0; i < list.Entries.Count; i++)
            {
                var entry = list.Entries[i];
                if (entry.Scope != ModListEntryScope.Client) continue;

                list.Entries[i] = new ModListEntry
                {
                    Name = entry.Name,
                    ModId = entry.ModId,
                    IsAddon = entry.IsAddon,
                    VersionId = entry.VersionId,
                    Version = entry.Version,
                    Guid = entry.Guid,
                    Folders = entry.Folders,
                    FitOverride = entry.FitOverride,
                    Edition = entry.Edition,
                    AddedAt = entry.AddedAt,
                    Scope = ModListEntryScope.Client | ModListEntryScope.Headless,
                    Configs = entry.Configs,
                };
            }
        }

        data.SchemaVersion = SchemaVersion;
    }

    private static void TidyProfileLinks(ModListData data)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = data.ProfileLinks.Count - 1; i >= 0; i--)
        {
            var link = data.ProfileLinks[i];
            if (string.IsNullOrWhiteSpace(link?.ProfileId) || data.Lists.All(l => l.Id != link.ListId) || !seen.Add(link.ProfileId))
                data.ProfileLinks.RemoveAt(i);
        }
    }

    public void Save(ModListData data)
    {
        data.SchemaVersion = SchemaVersion;

        _file.Write(data);
        Saved?.Invoke(data);
    }

    public ModList? Find(Guid id) => Load().Lists.FirstOrDefault(l => l.Id == id);

    //
    // Stores a list built elsewhere - a capture, an import, a fork. Replaces an existing list with
    // the same Id, so re-importing a newer revision of a list updates it rather than duplicating it.
    //
    // A snapshot is routed to its own slot rather than added, so there is one place that decides
    // where snapshots live and no caller can put one back among the browsable lists.
    //
    // WITH ONE EXCEPTION: a SERVED list never replaces a local one carrying the same Id. Ids are
    // guids, so that is not a coincidence - it is this machine's own list coming back off the server
    // it was published to, which is what happens the moment an operator points the app at their own
    // server. Replacing it turned the author's list read-only on the machine that wrote it, and
    // "Make a copy" became the only way back into a list they own. The local one is the master here;
    // the served copy is a copy of it, and it is dropped.
    //
    // Returns what is stored rather than what was passed, so a caller that goes on to show or follow
    // the list shows the one that is actually in the store.
    //
    public ModList Add(ModList list)
    {
        if (list.IsSnapshot) return SetSnapshot(list)!;

        var data = Load();

        if (list.Origin == ModListOrigin.Server
            && data.Lists.FirstOrDefault(l => l.Id == list.Id) is { IsEditable: true } mine)
        {
            return mine;
        }

        data.Lists.RemoveAll(l => l.Id == list.Id);
        data.Lists.Add(list);
        Save(data);
        return list;
    }

    //
    // Marks one list as the one this machine publishes, replacing whatever was marked before.
    //
    // Exactly one, because the server serves exactly one file. Two lists both claiming to be
    // published would be a claim the folder cannot honour, and the second publish would silently
    // overwrite the first - which is why this is one pointer rather than a flag per list.
    //
    // Refuses an id this store does not hold, like SetActive: a pointer at a list nobody can open
    // is a badge that never appears and a state nothing can clear.
    //
    public ModList? SetPublished(Guid id)
    {
        var data = Load();

        var published = data.Lists.FirstOrDefault(l => l.Id == id);
        if (published is null) return null;

        data.PublishedListId = id;
        Save(data);
        return published;
    }

    // The list this machine publishes, or null when it has never published one - or when the list
    // it published has since been deleted.
    public ModList? GetPublished()
    {
        var data = Load();
        return data.PublishedListId is null
            ? null
            : data.Lists.FirstOrDefault(l => l.Id == data.PublishedListId);
    }

    // OPEN-44 Q10 (b), Q18 (f): the entries of the lists this install follows, after the ones the list it publishes keeps off this machine.
    public IReadOnlyList<ModListEntry> GetFollowedEntries(ModListEntryScope machine)
    {
        var data = Load();

        List<ModListEntry> EntriesOf(Guid? id) =>
            id is null ? [] : data.Lists.FirstOrDefault(l => l.Id == id)?.Entries ?? [];

        return
        [
            .. EntriesOf(data.PublishedListId).Where(e => !ModList.ScopeApplies(e.EffectiveScope, machine)),
            .. EntriesOf(data.ActiveListId),
            .. EntriesOf(data.ActiveServerListId),
        ];
    }

    //
    // Replaces the one undo point. Null clears it - what reverting does, since you cannot revert
    // a revert. An apply that carries on from one of the same list that stopped early takes in what
    // that one changed. Keep up's runs are each undone on their own, so they pass carryOn false.
    //
    public ModList? SetSnapshot(ModList? snapshot, bool carryOn = true)
    {
        var data = Load();
        if (snapshot?.Added is { } added)
        {
            if (!carryOn) added.Stopped = false;
            else if (data.Snapshot is { Added: { Stopped: true } first } earlier && first.ListId == added.ListId) CarryOn(earlier, first, snapshot, added);
        }

        data.Snapshot = snapshot;
        Save(data);
        return snapshot;
    }

    private static void CarryOn(ModList earlier, ModListAdditions first, ModList snapshot, ModListAdditions added)
    {
        static bool Same(ModListEntry a, ModListEntry b) => a.ModId is not null && a.ModId == b.ModId && a.IsAddon == b.IsAddon;

        snapshot.Entries.RemoveAll(e => first.Entries.Any(f => Same(e, f)));
        added.Entries.AddRange(first.Entries.Where(f => !added.Entries.Any(e => Same(e, f))).ToList());

        foreach (var moved in first.Updated ?? [])
        {
            var here = snapshot.Entries.FindIndex(e => Same(e, moved));
            if (here >= 0 && earlier.Entries.Find(e => Same(e, moved)) is { } before) snapshot.Entries[here] = before;

            added.Updated ??= [];
            if (!added.Updated.Any(e => Same(e, moved))) added.Updated.Add(moved);
        }
    }

    public ModList? GetSnapshot() => Load().Snapshot;

    public void FinishUndo(ModList undone)
    {
        var data = Load();
        data.Snapshot = null;
        if (undone.Added is not { } added || added.ListId == data.ActiveListId) data.ActiveListId = null;
        Save(data);
    }

    public IReadOnlySet<string> GetPins() =>
        new HashSet<string>(JsonFileCache.Shared(_file.FilePath, Load).NeverAutoDisable, StringComparer.OrdinalIgnoreCase);

    public void SetPinned(IEnumerable<string> keys, bool pinned)
    {
        var normalised = keys
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Select(k => k.Trim().ToLowerInvariant())
            .Distinct()
            .ToList();

        if (normalised.Count == 0) return;

        var data = Load();

        var existing = new HashSet<string>(data.NeverAutoDisable, StringComparer.OrdinalIgnoreCase);

        if (pinned)
            data.NeverAutoDisable.AddRange(normalised.Where(k => !existing.Contains(k)));
        else
            data.NeverAutoDisable.RemoveAll(k => normalised.Contains(k, StringComparer.OrdinalIgnoreCase));

        Save(data);
    }

    public IReadOnlyList<ModList> GetLists() => JsonFileCache.Shared(_file.FilePath, Load).Lists;

    public Guid? GetActiveListId() => JsonFileCache.Shared(_file.FilePath, Load).ActiveListId;

    public IReadOnlyList<ProfileLink> GetProfileLinks() => JsonFileCache.Shared(_file.FilePath, Load).ProfileLinks;

    public ProfileLink? GetProfileLink(string profileId) =>
        GetProfileLinks().FirstOrDefault(l => SameProfile(l.ProfileId, profileId));

    public IReadOnlyList<ProfileLink> GetLinkedProfiles(Guid listId) =>
        [.. GetProfileLinks().Where(l => l.ListId == listId)];

    // OPEN-92 D2: null unlinks.
    public void LinkProfile(string profileId, Guid? listId)
    {
        if (string.IsNullOrWhiteSpace(profileId)) return;

        var data = Load();
        if (listId is { } wanted && data.Lists.All(l => l.Id != wanted)) return;

        var index = data.ProfileLinks.FindIndex(l => SameProfile(l.ProfileId, profileId));
        if ((index >= 0 ? data.ProfileLinks[index].ListId : (Guid?)null) == listId) return;

        if (index >= 0) data.ProfileLinks.RemoveAt(index);
        if (listId is { } id) data.ProfileLinks.Add(new ProfileLink(profileId, id));

        Save(data);
    }

    // OPEN-92 D4.
    public void MarkProfilePlayed(string profileId, DateTimeOffset when)
    {
        var data = Load();
        var index = data.ProfileLinks.FindIndex(l => SameProfile(l.ProfileId, profileId));
        if (index < 0) return;

        data.ProfileLinks[index] = data.ProfileLinks[index] with { LastPlayedAt = when };
        Save(data);
    }

    public void ForgetProfile(string profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId)) return;

        var data = Load();
        if (data.ProfileLinks.RemoveAll(l => SameProfile(l.ProfileId, profileId)) == 0) return;

        Save(data);
    }

    private static bool SameProfile(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    public void Rename(Guid id, string name)
    {
        var data = Load();
        var list = data.Lists.FirstOrDefault(l => l.Id == id);
        if (list is null || !list.IsEditable || list.Name == name) return;

        list.Name = name;
        list.UpdatedAt = DateTimeOffset.UtcNow;
        Save(data);
    }

    public void SetPolicy(Guid id, ModListPolicy policy)
    {
        var data = Load();
        var list = data.Lists.FirstOrDefault(l => l.Id == id);
        if (list is null || !list.IsEditable || list.Policy == policy) return;

        list.Policy = policy;
        list.UpdatedAt = DateTimeOffset.UtcNow;
        Save(data);
    }

    //
    // Replaces a local list's contents - the one write path for an edit, called when the user saves.
    // Refused for an imported or served list; Fork is the way to edit one of those.
    //
    // Entries are stored in the order given, so the caller decides it (ModListEntries.Sorted is what
    // capture and the page both use). Does not touch Revision - see BumpRevision for what moves it -
    // and does not touch a single file in the game folder. Applying the list is what does that.
    //
    public ModList? SetConfigsOff(Guid id, bool off)
    {
        var data = Load();
        if (data.Lists.FirstOrDefault(l => l.Id == id) is not { IsEditable: true } list) return null;

        list.ConfigsOff = off;
        Save(data);
        return list;
    }

    public ModList? ReplaceEntries(Guid id, IEnumerable<ModListEntry> entries)
    {
        var data = Load();
        var list = data.Lists.FirstOrDefault(l => l.Id == id);
        if (list is null || !list.IsEditable) return null;

        list.Entries.Clear();
        list.Entries.AddRange(entries);
        list.UpdatedAt = DateTimeOffset.UtcNow;
        Save(data);
        return list;
    }

    //
    // Stores the scopes an apply learned for an sp-mod list (see ModListScopeLearning). The one write
    // a read-only list takes from this app, because it is a fact about the mods' files rather than an
    // edit of what the list names. Leaves UpdatedAt alone - that is when the list was last read from
    // sp-mod - and so does Revision. Returns null when nothing was learned.
    //
    public ModList? LearnScopes(Guid id, IReadOnlyList<ModListCandidate> candidates)
    {
        var data = Load();
        var list = data.Lists.FirstOrDefault(l => l.Id == id);
        if (list is null) return null;

        var learned = ModListScopeLearning.Learn(list, candidates);
        if (learned is null) return null;

        list.Entries.Clear();
        list.Entries.AddRange(learned.Entries);
        list.SpModSource!.ScopesChecked.AddRange(learned.Checked);
        Save(data);
        return list;
    }

    //
    // Counts one more time this list has been put into effect.
    //
    // The revision moves here and nowhere else. Editing a list is thinking about it; applying one
    // is the arrangement of mods that actually existed on disk, and that is the thing worth
    // numbering - both for the person reading "rev 4" and for a receiver deciding whether the copy
    // they were sent is newer than the one they have. A list following an install (OPEN-87 Part B)
    // is the same kind of move: the mods on disk changed, and the list moved with them.
    //
    // Local lists only. The revision of a list somebody else wrote is theirs to number: bumping it
    // here would leave their next revision looking older than this copy of it.
    //
    public ModList? BumpRevision(Guid id)
    {
        var data = Load();
        var list = data.Lists.FirstOrDefault(l => l.Id == id);
        if (list is null || !list.IsEditable) return null;

        list.Revision++;
        list.UpdatedAt = DateTimeOffset.UtcNow;
        Save(data);
        return list;
    }

    // Copies an imported or served list into a new local list carrying a DerivedFrom pointer back
    // at it, so the original stays exactly as it was received.
    public ModList Fork(Guid id, string name, DateTimeOffset timestamp)
    {
        var data = Load();
        var source = data.Lists.FirstOrDefault(l => l.Id == id)
            ?? throw new InvalidOperationException($"No mod list with id {id}.");

        var fork = new ModList
        {
            Id = Guid.NewGuid(),
            Name = name,
            Description = source.Description,
            Revision = 1,
            Origin = ModListOrigin.Local,
            Policy = source.Policy,
            DerivedFrom = source.Id,
            SptVersion = source.SptVersion,
            CreatedAt = timestamp,
            UpdatedAt = timestamp,
        };

        fork.Entries.AddRange(source.Entries);
        data.Lists.Add(fork);
        Save(data);
        return fork;
    }

    // Removes the list. Clears the active pointer too when it was the one being followed, so the
    // install stops claiming to follow a list that no longer exists.
    public void Delete(Guid id)
    {
        var data = Load();
        if (data.Lists.RemoveAll(l => l.Id == id) == 0) return;

        if (data.ActiveListId == id) data.ActiveListId = null;
        if (data.ActiveServerListId == id) data.ActiveServerListId = null;
        data.ProfileLinks.RemoveAll(l => l.ListId == id);

        // The file in the server's config folder is left exactly where it is. Deleting the list here
        // is not a decision to stop serving, and a server quietly unpublishing because somebody
        // tidied their mod lists page would be a raid nobody could explain.
        if (data.PublishedListId == id) data.PublishedListId = null;

        Save(data);
    }

    // Marks which list the install is currently following, or null for none. One at a time.
    public void SetActive(Guid? id)
    {
        var data = Load();
        if (id is not null && data.Lists.All(l => l.Id != id)) return;
        if (data.ActiveListId == id) return;

        data.ActiveListId = id;
        Save(data);
    }

    public ModList? GetActive()
    {
        var data = Load();
        return data.ActiveListId is null ? null : data.Lists.FirstOrDefault(l => l.Id == data.ActiveListId);
    }

    //
    // Marks which SERVER list the install is following. Its own slot, so following a server does not
    // cost the user the personal list they were already following - see ModListData.
    //
    public void SetActiveServer(Guid? id)
    {
        var data = Load();
        if (id is not null && data.Lists.All(l => l.Id != id)) return;
        if (data.ActiveServerListId == id) return;

        data.ActiveServerListId = id;
        Save(data);
    }

    public ModList? GetActiveServer()
    {
        var data = Load();

        return data.ActiveServerListId is null
            ? null
            : data.Lists.FirstOrDefault(l => l.Id == data.ActiveServerListId);
    }
}
