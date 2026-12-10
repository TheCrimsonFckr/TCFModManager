namespace TCFModManager.Core.Models;

//
// OPEN-84: an archive that holds several editions, asked about before anything is placed. Current is
// the edition installed now when the user asked to change it; Missing, the one asked for that this
// version's archive no longer holds.
//
public sealed record EditionQuestion(
    string ModName,
    string? Version,
    IReadOnlyList<string> Editions,
    string? Current,
    string? Missing);
