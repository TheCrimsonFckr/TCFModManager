using System.Net;
using TCFModManager.Core.Services;
using TCFModManager.Core.SpModApi;
using Xunit;

namespace TCFModManager.Core.Tests;

//
// OPEN-86 M1 and M11: one change to an install at a time, and catalog pages asked again after a
// server error or a dropped connection.
//
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class InstallGateCollection
{
    public const string Name = "InstallGate";
}

[Collection(InstallGateCollection.Name)]
public class InstallGateTests
{
    [Fact]
    public async Task ASecondChangeWaitsForTheFirstAndIsToldWhoHoldsIt()
    {
        var release = new TaskCompletionSource();
        var order = new List<string>();
        InstallGateHolder? toldOf = null;

        var first = InstallGate.RunAsync(InstallWork.Install, "First", async () =>
        {
            lock (order) order.Add("first in");
            await release.Task;
            lock (order) order.Add("first out");
        });

        var second = InstallGate.RunAsync(InstallWork.Remove, "Second", () =>
        {
            lock (order) order.Add("second");
            return Task.CompletedTask;
        }, holder => toldOf = holder);

        await Task.Delay(100);
        Assert.False(second.IsCompleted);

        release.SetResult();
        await Task.WhenAll(first, second);

        Assert.Equal(["first in", "first out", "second"], order);
        Assert.Equal(new InstallGateHolder(InstallWork.Install, "First"), toldOf);
    }

    [Fact]
    public async Task WorkAlreadyInsideTheGatePassesStraightThrough()
    {
        var ran = await InstallGate.RunAsync(InstallWork.Remove, "Outer", () =>
            Task.Run(() => InstallGate.Run(InstallWork.Disable, "Inner", () => InstallGate.IsHeldHere)));

        Assert.True(ran);
        Assert.False(InstallGate.IsHeldHere);
    }

    [Fact]
    public async Task TheGateIsFreeAgainAfterAFailure()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            InstallGate.RunAsync<bool>(InstallWork.Install, "Fails", () => throw new InvalidOperationException()));

        Assert.True(await InstallGate.RunAsync(InstallWork.Install, "Next", () => Task.FromResult(true)));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadGateway, 0, 5)]
    [InlineData(HttpStatusCode.GatewayTimeout, 2, 30)]
    public void AServerErrorOnACatalogPageIsAskedAgain(HttpStatusCode status, int attempt, int seconds)
    {
        var ex = new SpModApiException(status, null, "server");
        Assert.Equal(TimeSpan.FromSeconds(seconds), DownloadRetryPolicy.Default.PageDelay(ex, attempt, CancellationToken.None));
    }

    [Fact]
    public void ACatalogPageGivesUpOnceTheDelaysAreUsedOrTheErrorIsTheCallers()
    {
        Assert.Null(DownloadRetryPolicy.Default.PageDelay(new SpModApiException(HttpStatusCode.BadGateway, null, "server"), 3, CancellationToken.None));
        Assert.Null(DownloadRetryPolicy.Default.PageDelay(new SpModApiException(HttpStatusCode.NotFound, null, "gone"), 0, CancellationToken.None));
        Assert.Equal(TimeSpan.FromSeconds(2),
            DownloadRetryPolicy.Default.PageDelay(new HttpRequestException(HttpRequestError.ConnectionError, "reset"), 0, CancellationToken.None));
    }
}
