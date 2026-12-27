using TCFModManager.Core.Models;

namespace TCFModManager.Core.Services;

// OPEN-103 S12: the last keep up run that changed the install, and the mods an Undo put back.
public sealed class KeepUpUndo
{
    private readonly HashSet<string> _held = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<string> _changed = [];
    private Guid? _point;

    public IReadOnlyCollection<string> Held => _held;

    public void Ran(ModList? undoPoint, IEnumerable<string> changed)
    {
        if (undoPoint is null) return;

        _point = undoPoint.Id;
        _changed = [.. changed];
    }

    public bool CanUndo(Guid? point, ModList? current) =>
        point is not null && point == _point && current?.Id == point;

    public void Undone()
    {
        Hold(_changed);
        _point = null;
        _changed = [];
    }

    public void Hold(IEnumerable<string> names) => _held.UnionWith(names);

    public bool IsHeld(ModListAction action) =>
        action.Kind is ModListActionKind.Install or ModListActionKind.Update or ModListActionKind.Disable
        && _held.Contains(action.Name);

    public void Release() => _held.Clear();
}
