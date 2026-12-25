using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;

namespace TCFModManager.Core.Services;

public enum LinuxShortcutProblem
{
    None,

    // This install has no SPT.Server.Linux.
    NoLinuxServer,

    // Started some way this app can't write down: Proton without umu, or a Wine it can't find.
    UnknownRunner,

    // Carries Error.
    WriteFailed,
}

public sealed record LinuxShortcutResult(LinuxShortcutProblem Problem, string? Path = null, Exception? Error = null);

// What the shortcut is called and what its window says. Worded by the App.
public sealed record LinuxShortcutTexts(
    string Name, string Description, string AppIsOpen, string ServerStopped, string NoUmu, string PressEnter);

// What this app runs in, as Linux paths. Program is the Proton folder for umu, or Wine itself.
public sealed record LinuxRunner(bool IsUmu, string Program, string Prefix, string? GameId = null);

//
// Quick play from the Linux desktop (OPEN-40 Q14): a script, run on Linux itself, that starts SPT's
// Linux server, waits for it, opens this app in the prefix it runs in now, and stops the server once
// the app and the game are closed.
//
public static partial class LinuxShortcut
{
    private const string ScriptName = "quick-play.sh";
    private const string IconName = "quick-play.png";
    private const string EntryName = "tcf-mod-manager-quick-play.desktop";
    private const string UmuDefaultGameId = "umu-default";

    /// <summary>Writes the script and its entries in the applications menu and on the desktop. Path is the Linux one.</summary>
    public static LinuxShortcutResult Create(string? installPath, string appExe, string appArgument, LinuxShortcutTexts texts, Action<string> writeIcon)
    {
        if (string.IsNullOrWhiteSpace(installPath)
            || !SptInstallationService.TryFindServerExe(installPath, out var serverExe)
            || Path.GetDirectoryName(serverExe) is not { } serverFolder
            || !File.Exists(Path.Combine(serverFolder, NativeServer.FileName))
            || WinePaths.ToHost(Path.Combine(serverFolder, NativeServer.FileName)) is not { } server)
        {
            return new LinuxShortcutResult(LinuxShortcutProblem.NoLinuxServer);
        }

        if (WinePaths.ToHost(appExe) is not { } app
            || FromNtPath(Environment.GetEnvironmentVariable("WINEHOMEDIR")) is not { } home
            || FindRunner(Environment.GetEnvironmentVariable, FindWine) is not { } runner)
        {
            return new LinuxShortcutResult(LinuxShortcutProblem.UnknownRunner);
        }

        try
        {
            Directory.CreateDirectory(AppPaths.DataDirectory);

            var icon = Path.Combine(AppPaths.DataDirectory, IconName);
            writeIcon(icon);

            var script = Path.Combine(AppPaths.DataDirectory, ScriptName);
            File.WriteAllText(script, Script(server, SptServerReadiness.PortsFor(serverExe), app, appArgument, runner, texts));

            var entry = DesktopEntry(texts, WinePaths.ToHost(script)!, WinePaths.ToHost(icon));
            var made = WriteEntry(Directory.CreateDirectory(ApplicationsFolder(home)).FullName, entry);
            if (DesktopFolder(home) is { } desktop) made = WriteEntry(desktop, entry);

            return new LinuxShortcutResult(LinuxShortcutProblem.None, WinePaths.ToHost(made) ?? made);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            return new LinuxShortcutResult(LinuxShortcutProblem.WriteFailed, Error: ex);
        }
    }

    internal static LinuxRunner? FindRunner(Func<string, string?> env, Func<string?> findWine)
    {
        var prefix = env("STEAM_COMPAT_DATA_PATH");

        if (!string.IsNullOrEmpty(prefix))
        {
            var proton = env("PROTONPATH");
            if (string.IsNullOrEmpty(env("UMU_ID")) || string.IsNullOrEmpty(proton)) return null;

            var gameId = env("GAMEID");
            return new LinuxRunner(true, proton, prefix, gameId is null or "" or UmuDefaultGameId ? null : gameId);
        }

        prefix = env("WINEPREFIX") is { Length: > 0 } set ? set : WinePaths.ToHost(FromNtPath(env("WINECONFIGDIR")));

        return prefix is not null && findWine() is { } wine ? new LinuxRunner(false, wine, prefix) : null;
    }

    // Wine's own program: bin/wine beside the lib/wine folder its loader is in, or that loader.
    private static string? FindWine()
    {
        if (FromNtPath(Environment.GetEnvironmentVariable("WINELOADER")) is not { } loader) return null;

        var lib = loader.LastIndexOf(@"\lib", StringComparison.OrdinalIgnoreCase);
        var program = lib > 0 ? loader[..lib] + @"\bin\wine" : loader;

        return WinePaths.ToHost(File.Exists(program) ? program : loader);
    }

    /// <summary>A path as Wine writes them in its own variables (\??\Z:\home\me), as Windows writes it.</summary>
    internal static string? FromNtPath(string? path) =>
        path is not null && path.StartsWith(@"\??\", StringComparison.Ordinal) && path.Length > 5 && path[5] == ':' ? path[4..] : null;

    internal static string Script(
        string server, IEnumerable<int> ports, string app, string appArgument, LinuxRunner runner, LinuxShortcutTexts texts)
    {
        var lines = new List<string>
        {
            "#!/usr/bin/env bash",
            $"server={Quote(server)}",
            $"app={Quote(app)}",
            $"export WINEPREFIX={Quote(runner.Prefix)}",
        };

        if (runner.IsUmu)
        {
            lines.Add($"export PROTONPATH={Quote(runner.Program)}");
            if (runner.GameId is not null) lines.Add($"export GAMEID={Quote(runner.GameId)}");
            lines.Add("PATH=\"$PATH:$HOME/.local/bin:$HOME/.local/share/lutris/runtime/umu\"");
        }
        else
        {
            lines.Add($"wine={Quote(runner.Program)}");
        }

        lines.AddRange(
        [
            "",
            "ready() {",
            $"  for port in {string.Join(' ', ports.Order())}; do",
            "    (exec 3<>\"/dev/tcp/127.0.0.1/$port\") 2>/dev/null && return 0",
            "  done",
            "  return 1",
            "}",
            "running() { pgrep -x SPT.Server.Linu >/dev/null; }",
            $"fail() {{ printf '\\n%s\\n' \"$1\"; read -rp {Quote(texts.PressEnter + " ")}; exit 1; }}",
            "",
            $"pgrep -f 'TCFModManager[.]exe' >/dev/null && fail {Quote(texts.AppIsOpen)}",
        ]);

        if (runner.IsUmu) lines.Add($"command -v umu-run >/dev/null || fail {Quote(texts.NoUmu)}");

        lines.AddRange(
        [
            "",
            "if ! ready && ! running; then",
            "  (cd \"${server%/*}\" && exec \"$server\") &",
            "  pid=$!",
            "  trap 'kill \"$pid\" 2>/dev/null; wait \"$pid\"' EXIT",
            "fi",
            "",
            "until ready; do",
            "  sleep 1",
            $"  ready || running || fail {Quote(texts.ServerStopped)}",
            "done",
            "",
        ]);

        if (runner.IsUmu)
        {
            lines.Add($"env -u DOTNET_ROOT umu-run \"$app\" {appArgument}");
        }
        else
        {
            lines.Add($"env -u DOTNET_ROOT \"$wine\" \"$app\" {appArgument}");
            lines.Add("while pgrep -f 'SPT[.]Launcher[.]exe|EscapeFromTarkov[.]exe' >/dev/null; do sleep 5; done");
        }

        return string.Join('\n', lines) + "\n";
    }

    internal static string DesktopEntry(LinuxShortcutTexts texts, string script, string? icon) =>
        string.Join('\n',
        [
            "[Desktop Entry]",
            "Type=Application",
            $"Name={EntryValue(texts.Name)}",
            $"Comment={EntryValue(texts.Description)}",
            $"Exec=bash {ExecArgument(script)}",
            $"Icon={EntryValue(icon ?? "applications-games")}",
            "Categories=Game;",
            "Terminal=true",
        ]) + "\n";

    // One word for bash, whatever it holds.
    internal static string Quote(string value) => $"'{value.Replace("'", @"'\''")}'";

    private static string EntryValue(string value) => value.ReplaceLineEndings(" ").Replace(@"\", @"\\");

    // A quoted argument of an Exec line: quoted first, then written as an entry's value.
    internal static string ExecArgument(string value)
    {
        var quoted = new StringBuilder();
        foreach (var c in value)
        {
            if (c is '"' or '`' or '$' or '\\') quoted.Append('\\');
            quoted.Append(c == '%' ? "%%" : c);
        }

        return EntryValue($"\"{quoted}\"");
    }

    private static string ApplicationsFolder(string home) =>
        Environment.GetEnvironmentVariable("WINE_HOST_XDG_DATA_HOME") is ['/', ..] data
            ? Path.Combine(FromHost(data), "applications")
            : Path.Combine(home, ".local", "share", "applications");

    private static string? DesktopFolder(string home)
    {
        var dirs = Path.Combine(home, ".config", "user-dirs.dirs");
        var named = File.Exists(dirs) ? ReadDesktop(File.ReadAllText(dirs)) : null;

        var folder = named switch
        {
            null => Path.Combine(home, "Desktop"),
            ['/', ..] => FromHost(named),
            _ => Path.Combine(home, named.Replace('/', '\\')),
        };

        return named != "" && Directory.Exists(folder) ? folder : null;
    }

    /// <summary>The desktop folder in a user-dirs.dirs: a Linux path, or one inside the home folder. Empty when it is the home folder.</summary>
    internal static string? ReadDesktop(string userDirs)
    {
        if (DesktopSetting.Match(userDirs) is not { Success: true } match) return null;

        var value = match.Groups[1].Value.TrimEnd('/');
        return value.StartsWith("$HOME", StringComparison.Ordinal) ? value["$HOME".Length..].TrimStart('/') : value;
    }

    [GeneratedRegex("^\\s*XDG_DESKTOP_DIR=\"([^\"]*)\"", RegexOptions.Multiline)]
    private static partial Regex DesktopSetting { get; }

    private static string FromHost(string hostPath) => "Z:" + hostPath.Replace('/', '\\');

    private static string WriteEntry(string folder, string entry)
    {
        var path = Path.Combine(folder, EntryName);
        File.WriteAllText(path, entry);
        MakeExecutable(path);
        return path;
    }

    private static void MakeExecutable(string path)
    {
        if (!OperatingSystem.IsWindows()) return;

        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            if (identity.User is not { } user) return;

            var file = new FileInfo(path);
            var security = file.GetAccessControl();
            security.SetAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl, AccessControlType.Allow));
            file.SetAccessControl(security);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                       or PlatformNotSupportedException or System.Security.SecurityException)
        {
            AppLog.Debug("Launch", $"couldn't make {path} executable: {ex.Message}");
        }
    }
}
