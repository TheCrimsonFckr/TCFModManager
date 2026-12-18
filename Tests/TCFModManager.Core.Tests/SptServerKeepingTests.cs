using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

public class SptServerKeepingTests
{
    [Theory]
    [InlineData("4.1.7", true)]
    [InlineData("4.1.8", true)]
    [InlineData("4.2.0", true)]
    [InlineData("5.0.0", true)]
    [InlineData("5.0.2", true)]
    [InlineData("4.1.6", false)]
    [InlineData("4.1.0", false)]
    [InlineData("4.0.13", false)]
    [InlineData("3.11.4", false)]
    [InlineData("4.1.7-beta", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("not a version", false)]
    public void Only_4_1_7_and_newer_keep_a_missing_mods_content(string? version, bool expected) =>
        Assert.Equal(expected, SptServerKeeping.KeepsModdedContent(version));
}
