using TCFModManager.App.Localization;
using TCFModManager.Core.Services;

namespace TCFModManager.App.Services;

// Why a mod couldn't be moved, as the end of a sentence that names the mod.
public static class ModMoveProblems
{
    public static string Reason(ModDisableFailure failure) => failure.Problem switch
    {
        ModMoveProblem.NoDestination => Strings.Move_NoDestination,
        ModMoveProblem.DestinationTaken => LocalizationService.Text(Strings.Move_DestinationTakenFormat, failure.Path),
        ModMoveProblem.ChangedSince => Strings.Move_ChangedSince,
        _ => failure.Detail ?? failure.Problem.ToString(),
    };
}
