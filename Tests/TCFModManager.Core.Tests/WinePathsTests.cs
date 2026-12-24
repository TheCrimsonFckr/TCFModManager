using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

public class WinePathsTests
{
    [Theory]
    [InlineData("/home/me/spt", "/home/me/spt/", true)]
    [InlineData("/home/me/spt", "/home/me/SPT", false)]
    [InlineData("/home/me/spt", null, false)]
    [InlineData(null, null, false)]
    public void Same_goes_by_the_linux_path(string? a, string? b, bool expected) => Assert.Equal(expected, WinePaths.IsSame(a, b));

    [Theory]
    [InlineData("/home/me/spt/EscapeFromTarkov.exe", "/home/me/spt", "EscapeFromTarkov.exe")]
    [InlineData("/home/me/spt/SPT_Runtime/SPT.Server.exe", "/home/me/spt/", "SPT_Runtime/SPT.Server.exe")]
    [InlineData("/home/me/spt 4.1/EscapeFromTarkov.exe", "/home/me/spt", null)]
    [InlineData("/home/me/spt", "/home/me/spt", null)]
    [InlineData("/home/me/spt", "/", "home/me/spt")]
    [InlineData(null, "/home/me/spt", null)]
    [InlineData("/home/me/spt", null, null)]
    public void Inside_is_told_from_beside(string? path, string? folder, string? expected) =>
        Assert.Equal(expected, WinePaths.RelativeTo(path, folder));

    [Fact]
    public void Outside_wine_nothing_matches_and_paths_are_left_alone()
    {
        var here = Path.GetTempPath();

        Assert.Null(WinePaths.ToHost(here));
        Assert.False(WinePaths.Same(here, here));
        Assert.Equal(here, WinePaths.AsSeenFrom(here, Path.GetPathRoot(here)!));
    }

    [Fact]
    public void A_stamp_matches_its_own_install_only()
    {
        var install = Path.Combine(Path.GetTempPath(), "SPT");

        Assert.True(InstallStamp.Matches(InstallStamp.Of(install), install + Path.DirectorySeparatorChar));
        Assert.False(InstallStamp.Matches(InstallStamp.Of(install + " 4.1"), install));
        Assert.False(InstallStamp.Matches(null, install));
    }
}
