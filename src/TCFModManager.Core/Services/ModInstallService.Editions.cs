using TCFModManager.Core.Models;

namespace TCFModManager.Core.Services;

public sealed partial class ModInstallService
{
    //
    // OPEN-84: which edition folder of an archive that holds several to install. The target's own
    // (a list entry's) comes first, then the one on the record. With neither, or one the archive no
    // longer holds, the user is asked; with no one to ask, the install is refused as SeveralEditions.
    //
    private async Task<string> PickEditionAsync(
        InstallTarget target,
        ModVersion version,
        IReadOnlyList<string> editions,
        Func<EditionQuestion, CancellationToken, Task<string?>>? chooseEdition,
        CancellationToken ct)
    {
        var stored = manifestService.Load().Mods.FirstOrDefault(target.Matches)?.Edition;
        var wanted = target.ChangeEdition ? null : target.Edition ?? stored;

        if (Match(editions, wanted) is { } kept)
        {
            AppLog.Info("Install", $"{target.Name} {version.Version}: installing edition {kept}");
            return kept;
        }

        var missing = target.ChangeEdition ? null : wanted;
        if (missing is not null) AppLog.Info("Install", $"{target.Name} {version.Version}: edition {missing} isn't in this archive");

        if (chooseEdition is null)
        {
            throw new ModInstallException(ModInstallFailure.SeveralEditions)
            {
                ModName = target.Name,
                Version = version.Version,
                Editions = editions,
                Edition = missing,
            };
        }

        var question = new EditionQuestion(target.Name, version.Version, editions, target.ChangeEdition ? stored : null, missing);
        var picked = await chooseEdition(question, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        if (Match(editions, picked) is not { } chosen) throw new OperationCanceledException(ct);

        AppLog.Info("Install", $"{target.Name} {version.Version}: picked edition {chosen}");
        return chosen;
    }

    private static string? Match(IReadOnlyList<string> editions, string? name) =>
        string.IsNullOrWhiteSpace(name)
            ? null
            : editions.FirstOrDefault(e => string.Equals(e, name.Trim(), StringComparison.OrdinalIgnoreCase));
}
