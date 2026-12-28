using TCFModManager.Core.ServerMap;
using Xunit;

namespace TCFModManager.Core.Tests;

public class ServerMapAddonNoticeTests
{
    private static readonly InstalledServerMapMod Installed = new()
    {
        PayloadPath = "p", PayloadVersion = "0.3.1", StubPath = "s", StubVersion = "0.3.1",
    };

    private static readonly ServerHello AddonHello = new() { ModVersion = "1.3.1+887c513", Capabilities = ["list", "clients"] };

    private static readonly ServerHello AppHello = new() { Capabilities = ["app", "list", "clients"] };

    [Fact]
    public void ThisMachinesServerHasTheAddon()
    {
        var notice = ServerMapAddonNotice.For(Installed, connected: null)!;

        Assert.True(notice.IsHere);
        Assert.Equal("0.3.1", notice.Version);
        Assert.False(notice.PartsDiffer);
    }

    [Fact]
    public void NoAddonAnywhereSaysNothing() => Assert.Null(ServerMapAddonNotice.For(null, null));

    [Fact]
    public void WhatRemoveLeavesBehindIsNotTheAddon()
    {
        var left = Installed with { StubPath = null, StubVersion = null };

        Assert.False(left.Runs);
        Assert.Null(ServerMapAddonNotice.For(left, null));
        Assert.False(ServerMapAddonNotice.For(left, AddonHello)!.IsHere);
    }

    [Fact]
    public void TheConnectedServerRunsTheAddon()
    {
        var notice = ServerMapAddonNotice.For(null, AddonHello)!;

        Assert.False(notice.IsHere);
        Assert.Equal("0.3.1", notice.Version);
    }

    [Fact]
    public void AConnectedServerSharedByTheAppSaysNothing() => Assert.Null(ServerMapAddonNotice.For(null, AppHello));

    [Fact]
    public void ThisMachinesOwnAddonComesFirst() => Assert.True(ServerMapAddonNotice.For(Installed, AddonHello)!.IsHere);

    [Fact]
    public void PartsThatDontMatchAreReported()
    {
        var notice = ServerMapAddonNotice.For(Installed with { StubVersion = "0.1.0" }, null)!;

        Assert.True(notice.PartsDiffer);
        Assert.Equal("0.1.0", notice.StubVersion);
    }
}
