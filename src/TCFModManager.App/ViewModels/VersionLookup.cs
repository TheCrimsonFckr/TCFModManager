using TCFModManager.Core.Models;

namespace TCFModManager.App.ViewModels;

// Finds the version a queued download is for, with its link. waiting is told of each wait sp-mod asks for.
public delegate Task<ModVersion?> VersionLookup(IProgress<TimeSpan> waiting, CancellationToken ct);
