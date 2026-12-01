using Xunit;
using TCFModManager.Core.Services;

namespace TCFModManager.Core.Tests;

public sealed class ArchiveLayoutServerRootTests
{
    private static string Os(string forward) => forward.Replace('/', Path.DirectorySeparatorChar);

    private static string Remap(string forward, string serverRoot) =>
        ArchiveLayout.RemapForServerRoot(Os(forward), serverRoot).Replace('\\', '/');

    [Theory]
    [InlineData("user/mods/Dwv/db/a.json", "SPT_Runtime", "SPT_Runtime/user/mods/Dwv/db/a.json")]
    [InlineData("user/mods/Dwv/db/a.json", "SPT", "SPT/user/mods/Dwv/db/a.json")]
    [InlineData("SPT/user/mods/Dwv/db/a.json", "SPT_Runtime", "SPT_Runtime/user/mods/Dwv/db/a.json")]
    [InlineData("SPT_Runtime/user/mods/Dwv/db/a.json", "SPT", "SPT/user/mods/Dwv/db/a.json")]
    [InlineData("SPT_Runtime/user/mods/Dwv/db/a.json", "SPT_Runtime", "SPT_Runtime/user/mods/Dwv/db/a.json")]
    [InlineData("spt/User/mods/Dwv/a.json", "SPT_Runtime", "SPT_Runtime/User/mods/Dwv/a.json")]
    [InlineData("SPT/user", "SPT_Runtime", "SPT_Runtime/user")]
    public void ServerContentLandsUnderThisInstallsServerRoot(string archive, string serverRoot, string expected) =>
        Assert.Equal(expected, Remap(archive, serverRoot));

    [Theory]
    [InlineData("BepInEx/plugins/Dwv/Dwv.dll", "SPT_Runtime")]
    [InlineData("SPT/SPT_Data/thing.json", "SPT_Runtime")]
    [InlineData("SPT/user/mods/Dwv/a.json", "")]
    public void EverythingElseStaysWhereItIs(string archive, string serverRoot) =>
        Assert.Equal(archive, Remap(archive, serverRoot));
}
