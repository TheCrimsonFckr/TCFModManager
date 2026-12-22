using TCFModManager.Core.Services;

namespace TCFModManager.Core.ServerMap;

//
// Finds the Server Map mod's config folder on THIS machine: the place the operator's published list
// and the server's shared key both live.
//
// Layouts are probed rather than mapped, the same way the server's own PayloadLoader finds its
// payload: from a starting folder, look for the folder there and at each folder above it. That
// covers the app sitting beside the install, inside it, and the 4.0 vs 4.1 difference in where the
// server half lives, without this class knowing which is which.
//
// Nothing here decides whether this machine IS a server. The folder existing is the honest test,
// and it is the one that matters: it means whoever is at this keyboard already owns those files.
//
public static class ServerMapConfigFolder
{
    //
    // TCFModManager\data\ServerMap\ - under data\, with everything else the app keeps. Each folder
    // is matched without regard to case (OPEN-74): it was Data\ before v1.32.0, and a Linux file
    // system tells the two apart.
    //
    // It used to be TCFModManager\ServerMap\config\, beside the payload, on the reasoning that a
    // payload folder is what an update replaces and the operator's list must not be collateral.
    // That was right about the payload and wrong about the scope: what actually gets replaced is
    // the whole TCFModManager\ folder, and ServerMap\ sat inside it with nothing marking it as
    // something to keep. Data\ is the folder that is already understood - by the app's own updater,
    // which lays a new build over the old one specifically so Data\ and Staging\ survive, and by
    // anyone deploying by hand, who knows not to throw it away.
    //
    private static readonly string[] Segments = ["TCFModManager", "data", "ServerMap"];

    //
    // Both starting points are tried because either can be the odd one out: the app usually lives in
    // <SPT root>\TCFModManager\, so its own folder finds it immediately, but an install managed from
    // an app copied elsewhere only resolves from the configured SPT path.
    //
    public static bool TryFind(string? sptInstallPath, out string directory, string? appDirectory = null)
    {
        var starts = new[] { appDirectory ?? AppContext.BaseDirectory, sptInstallPath };

        foreach (var start in starts)
        {
            if (TryFindFrom(start, Segments, out directory)) return true;
        }

        // Made by this app beside its own data, whatever the folder it sits in is called.
        directory = Own(appDirectory);
        if (Directory.Exists(directory)) return true;

        directory = "";
        return false;
    }

    // Where the folder is, making one beside this app's data when there is none yet (OPEN-101).
    public static string FindOrCreate(string? sptInstallPath, string? appDirectory = null)
    {
        if (TryFind(sptInstallPath, out var directory, appDirectory)) return directory;

        directory = Own(appDirectory);
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static string Own(string? appDirectory) =>
        Path.Combine(appDirectory is null ? AppPaths.DataDirectory : Path.Combine(appDirectory, "data"), "ServerMap");

    // The config folder at or above startDirectory, if there is one.
    public static bool TryFindFrom(string? startDirectory, out string directory) =>
        TryFindFrom(startDirectory, Segments, out directory);

    // start\segments..., each folder as it is on disk: the exact name first, then one differing only
    // in case, then the name itself when there is neither.
    private static string Resolve(string start, string[] segments)
    {
        var path = start;
        foreach (var segment in segments) path = OnDisk(path, segment);
        return path;
    }

    private static string OnDisk(string parent, string name)
    {
        try
        {
            if (Directory.Exists(parent))
            {
                var names = Directory.EnumerateDirectories(parent).Select(Path.GetFileName).ToList();
                var match = names.FirstOrDefault(n => string.Equals(n, name, StringComparison.Ordinal))
                    ?? names.FirstOrDefault(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
                if (match is not null) return Path.Combine(parent, match);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return Path.Combine(parent, name);
    }

    private static bool TryFindFrom(string? startDirectory, string[] segments, out string directory)
    {
        directory = "";

        if (string.IsNullOrWhiteSpace(startDirectory)) return false;

        DirectoryInfo? current;
        try
        {
            current = new DirectoryInfo(startDirectory!);
        }
        catch (Exception ex) when (ex is ArgumentException or PathTooLongException)
        {
            return false;
        }

        while (current != null)
        {
            var candidate = Resolve(current.FullName, segments);

            if (Directory.Exists(candidate))
            {
                directory = candidate;
                return true;
            }

            current = current.Parent;
        }

        return false;
    }
}
