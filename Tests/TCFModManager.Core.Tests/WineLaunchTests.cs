using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

public class WineLaunchTests
{
    [Theory]
    [InlineData("/usr/share/dotnet", true)]
    [InlineData("/", true)]
    [InlineData(@"C:\Program Files\dotnet", false)]
    [InlineData(@"Z:\home\me\dotnet", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void A_dotnet_root_is_dropped_only_when_it_is_a_linux_path(string? value, bool expected) =>
        Assert.Equal(expected, WineLaunch.IsHostPath(value));

    [Theory]
    [InlineData("winhttp=n,b", true)]
    [InlineData("mscoree=;WinHTTP.dll=n", true)]
    [InlineData("version,*winhttp=n,b", true)]
    [InlineData("winhttp=", true)]
    [InlineData("mshtml=d;version=winhttp", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Reads_whether_wine_was_told_about_winhttp(string? value, bool expected) =>
        Assert.Equal(expected, WineLaunch.OverridesWinhttp(value));

    [Theory]
    [InlineData(unchecked((int)0x80008083), true)]
    [InlineData(unchecked((int)0x80008096), true)]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(unchecked((int)0xE0434352), false)]
    public void Dotnet_missing_is_told_from_other_exits(int exitCode, bool expected) =>
        Assert.Equal(expected, SptLaunchService.IsDotnetMissing(exitCode));

    [Theory]
    [InlineData("""{"runtimeOptions":{"tfm":"net10.0"}}""", 10)]
    [InlineData("""{"runtimeOptions":{"tfm":"net9.0"}}""", 9)]
    [InlineData("""{"runtimeOptions":{"tfm":"netcoreapp3.1"}}""", null)]
    [InlineData("""{"runtimeOptions":{"tfm":5}}""", null)]
    [InlineData("""{"runtimeOptions":{}}""", null)]
    [InlineData("not json", null)]
    public void Reads_the_dotnet_version_the_server_asks_for(string json, int? expected) =>
        Assert.Equal(expected, SptLaunchService.ReadDotnetMajor(json));

    [Theory]
    [InlineData("SPT.Server.runtimeconfig.json", true)]
    [InlineData("SPT.Server.dll", true)]
    [InlineData("SPT.Server.Linux", true)]
    [InlineData("package.json", false)]
    public void A_dotnet_server_is_told_by_the_files_beside_it(string beside, bool expected)
    {
        var folder = Directory.CreateTempSubdirectory("dotnet-server-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, beside), "");
            Assert.Equal(expected, SptLaunchService.IsDotnetServer(Path.Combine(folder, "SPT.Server.exe")));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void No_server_started_here_is_not_missing_dotnet()
    {
        Assert.False(SptLaunchService.LastServerLackedDotnet(null));
        Assert.False(SptLaunchService.LastServerLackedDotnet(Path.GetTempPath()));
    }
}
