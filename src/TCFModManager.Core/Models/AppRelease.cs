using System.Text.RegularExpressions;

namespace TCFModManager.Core.Models;

//
// One published version of this app on sp-mod, with its release notes as the HTML sp-mod stores
// them in. Null notes means the version was published without any.
//
public sealed partial record AppRelease(string Version, DateTimeOffset? PublishedAt, string? Notes)
{
    // OPEN-102 S7: the notes say "Required update" on a line or in bold of its own.
    public bool IsRequired => Notes is not null && RequiredMark().IsMatch(Notes);

    [GeneratedRegex(@"(?:^|>|\*\*)[ \t#]*Required[ ]update[ \t]*[.:!]?[ \t]*(?:<|\*\*|\r|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex RequiredMark();
}
