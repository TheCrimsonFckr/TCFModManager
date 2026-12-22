using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

// OPEN-100 P1: a removal runs off the caller's thread, on one the process waits for.
[Collection(InstallGateCollection.Name)]
public class ForegroundTaskTests
{
    [Fact]
    public async Task RunsOnAThreadOfItsOwnThatTheProcessWaitsFor()
    {
        var caller = Environment.CurrentManagedThreadId;

        var (thread, background) = await ForegroundTask.Run(() => (Environment.CurrentManagedThreadId, Thread.CurrentThread.IsBackground));

        Assert.NotEqual(caller, thread);
        Assert.False(background);
    }

    [Fact]
    public async Task AFailureReachesTheCaller() =>
        await Assert.ThrowsAsync<InvalidOperationException>(() => ForegroundTask.Run<bool>(() => throw new InvalidOperationException()));

    [Fact]
    public async Task ACancelledCallNeverStarts()
    {
        var ran = false;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ForegroundTask.Run(() => ran = true, new CancellationToken(canceled: true)));

        Assert.False(ran);
    }

    [Fact]
    public async Task WorkStartedInsideTheGatePassesStraightThrough()
    {
        var ran = await InstallGate.RunAsync(InstallWork.Remove, "Outer", () =>
            ForegroundTask.Run(() => InstallGate.Run(InstallWork.Remove, "Inner", () => InstallGate.IsHeldHere)));

        Assert.True(ran);
    }
}
