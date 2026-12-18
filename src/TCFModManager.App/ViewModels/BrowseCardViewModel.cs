using TCFModManager.App.Localization;
using TCFModManager.Core.Models;

namespace TCFModManager.App.ViewModels;

// One card in Browse's grid: a mod (ModCardViewModel) or an addon (AddonCardViewModel, OPEN-89).
public abstract class BrowseCardViewModel : LocalizedViewModel
{
    public abstract ListingKey Key { get; }

    public virtual void RefreshFollowed()
    {
    }

    public virtual void RefreshPin(IReadOnlySet<string> pins)
    {
    }
}
