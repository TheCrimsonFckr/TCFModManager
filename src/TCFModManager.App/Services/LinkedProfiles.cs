using TCFModManager.Core.Models;
using TCFModManager.Core.Services;

namespace TCFModManager.App.Services;

// OPEN-92 Q11: profiles linked to a list other than the one this install plays with.
internal static class LinkedProfiles
{
    public static IReadOnlySet<string> OnOtherLists() => OnOtherLists(AppServices.ModLists.GetActiveListId());

    public static IReadOnlySet<string> OnOtherLists(ModList applying) =>
        applying.Origin == ModListOrigin.Server || applying.IsSnapshot ? OnOtherLists() : OnOtherLists(applying.Id);

    public static IReadOnlySet<string> OnOtherLists(Guid? playing) =>
        AppServices.ModLists.GetProfileLinks()
            .Where(l => l.ListId != playing)
            .Select(l => l.ProfileId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static bool PlaysWithAnotherList(string? profileId) =>
        !string.IsNullOrWhiteSpace(profileId) && OnOtherLists().Contains(profileId);

    public static LogDiagnosis WithoutOtherLists(LogDiagnosis diagnosis)
    {
        var skip = OnOtherLists();
        if (skip.Count == 0) return diagnosis;

        return diagnosis with { Findings = [.. diagnosis.Findings.Where(f => f.Profiles is not { Count: > 0 } ids || !ids.All(skip.Contains))] };
    }
}
