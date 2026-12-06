namespace TCFModManager.Core.Models;

// OPEN-87 A-Q1: what the download queue does when an install finds this install's server running.
public enum ServerRunningOnUpdate
{
    // Waits for it to close (CLOSED-67).
    Wait,

    // Stops it once no raid is running, installs, and starts it again.
    StopInstallStart,
}
