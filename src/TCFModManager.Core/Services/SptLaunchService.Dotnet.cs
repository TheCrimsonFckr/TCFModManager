using System.Diagnostics;
using System.Text.Json;

namespace TCFModManager.Core.Services;

// Whether the server or launcher this app started stopped because .NET is missing, read from its exit code.
public static partial class SptLaunchService
{
    // .NET's own exit codes: CoreHostLibMissingFailure and FrameworkMissingFailure.
    private const int DotnetNotFound = unchecked((int)0x80008083);
    private const int DotnetFrameworkMissing = unchecked((int)0x80008096);

    private static readonly Lock LastServerLock = new();

    private static Process? _lastServer;
    private static string? _lastServerExe;
    private static bool _dotnetMissingLogged;

    private static void RememberServer(Process process, string exePath)
    {
        lock (LastServerLock)
        {
            _lastServer?.Dispose();
            _lastServer = process;
            _lastServerExe = exePath;
            _dotnetMissingLogged = false;
        }
    }

    public static bool IsDotnetMissing(int exitCode) => exitCode is DotnetNotFound or DotnetFrameworkMissing;

    /// <summary>Whether the server this app last started here has stopped because .NET is missing.</summary>
    public static bool LastServerLackedDotnet(string? installPath)
    {
        if (string.IsNullOrWhiteSpace(installPath)) return false;

        lock (LastServerLock)
        {
            if (_lastServer is null || _lastServerExe is null || !ModInstallService.RunsInside(_lastServerExe, installPath)) return false;

            try
            {
                if (!_lastServer.HasExited || !IsDotnetMissing(_lastServer.ExitCode)) return false;

                if (!_dotnetMissingLogged) AppLog.Warn("Launch", $"the server stopped at once: .NET is missing (exit code 0x{_lastServer.ExitCode:X8})");
                _dotnetMissingLogged = true;
                return true;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
            {
                AppLog.Debug("Launch", $"couldn't read the server's exit code: {ex.Message}");
                return false;
            }
        }
    }

    // Waits for the process to close, and lets go of it.
    private static async Task<bool> LackedDotnetAsync(Process process)
    {
        using (process)
        {
            try
            {
                await process.WaitForExitAsync().ConfigureAwait(false);
                if (!IsDotnetMissing(process.ExitCode)) return false;

                AppLog.Warn("Launch", $"the launcher couldn't start: .NET is missing (exit code 0x{process.ExitCode:X8})");
                return true;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
            {
                AppLog.Debug("Launch", $"couldn't read the launcher's exit code: {ex.Message}");
                return false;
            }
        }
    }

    /// <summary>Whether a server is SPT's .NET one (4.0 and later), going by the files beside it.</summary>
    internal static bool IsDotnetServer(string exePath) =>
        File.Exists(Path.ChangeExtension(exePath, ".runtimeconfig.json"))
        || File.Exists(Path.ChangeExtension(exePath, ".dll"))
        || File.Exists(Path.Combine(Path.GetDirectoryName(exePath) ?? "", NativeServer.FileName));

    /// <summary>The .NET major version this install's server or launcher asks for, or null when its runtimeconfig.json doesn't say.</summary>
    public static int? DotnetMajorFor(string? installPath, SptLaunchTarget target = SptLaunchTarget.Server)
    {
        if (Describe(installPath, target).ExePath is not { } exePath) return null;

        var config = Path.ChangeExtension(exePath, ".runtimeconfig.json");

        try
        {
            return File.Exists(config) ? ReadDotnetMajor(File.ReadAllText(config)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Debug("Launch", $"couldn't read {config}: {ex.Message}");
            return null;
        }
    }

    public static int? ReadDotnetMajor(string runtimeConfigJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(runtimeConfigJson);

            return doc.RootElement.TryGetProperty("runtimeOptions", out var options)
                && options.TryGetProperty("tfm", out var tfm)
                && tfm.GetString() is { } name
                && name.StartsWith("net", StringComparison.OrdinalIgnoreCase)
                && Version.TryParse(name[3..], out var version)
                ? version.Major
                : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }
}
