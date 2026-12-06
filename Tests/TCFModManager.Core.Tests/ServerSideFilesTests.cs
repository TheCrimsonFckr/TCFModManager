using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

// OPEN-87 A-Q7.
public sealed class ServerSideFilesTests
{
    [Fact]
    public void BepInExOnly_IsNotTheServers() =>
        Assert.False(ServerSideFiles.Touched(["BepInEx/plugins/Foo/Foo.dll", "BepInEx/config/com.foo.cfg", @"BepInEx\patchers\Bar.dll"]));

    [Theory]
    [InlineData("user/mods/Foo/Foo.dll")]
    [InlineData("SPT/user/mods/Foo/config.json")]
    [InlineData("SPT_Data/configs/http.json")]
    [InlineData("Foo.dll")]
    [InlineData("BepInExtra/plugins/Foo.dll")]
    public void AnythingElse_IsTheServers(string path) =>
        Assert.True(ServerSideFiles.Touched(["BepInEx/plugins/Foo/Foo.dll", path]));

    [Fact]
    public void Nothing_IsNotTheServers() => Assert.False(ServerSideFiles.Touched([]));

    [Fact]
    public void CaseAndLeadingSlash_AreIgnored() => Assert.True(ServerSideFiles.IsClientOnly("/bepinex/plugins/Foo.dll"));
}
