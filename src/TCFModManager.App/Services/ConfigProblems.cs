using TCFModManager.App.Localization;
using TCFModManager.Core.Services;

namespace TCFModManager.App.Services;

// What the user is told about config text that can't be saved.
public static class ConfigProblems
{
    public static string Describe(ModConfigFault fault) => fault switch
    {
        { IsEmpty: true } => Strings.Configs_FaultEmpty,
        { Line: { } line, Position: { } position } => LocalizationService.Text(Strings.Configs_FaultAtFormat, line, position, fault.Detail),
        _ => fault.Detail ?? string.Empty,
    };
}
