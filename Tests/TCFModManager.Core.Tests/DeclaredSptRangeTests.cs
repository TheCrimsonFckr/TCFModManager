using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

// OPEN-95 item 6: a server mod's declared SPT range, read as SPT's mod loader reads it.
public class DeclaredSptRangeTests
{
    [Theory]
    [InlineData("~4.1.0", "4.1.6", true)]
    [InlineData("^4.0.0", "4.1.6", true)]
    [InlineData(">=4.1.0 <4.2.0", "4.1.6", true)]
    [InlineData("4.1.x", "4.1.6", true)]
    [InlineData("~4.1.0 || ~4.0.0", "4.1.6", true)]
    [InlineData("~4.0.0", "4.1.6", false)]
    [InlineData("~4.1.7", "4.1.6", false)]
    [InlineData(">=4.1.0 <4.2.0", "5.0.0", false)]
    public void ReadsTheRangeAsSptDoes(string declared, string spt, bool accepts)
    {
        Assert.Equal(accepts, DeclaredSptRange.Accepts(declared, spt));
    }

    [Fact]
    public void TwoPartTilde_IsOneMinorLine_NotTheWholeMajor()
    {
        Assert.False(DeclaredSptRange.Accepts("~4.0", "4.1.6"));
        Assert.True(SptVersionMatcher.IsSatisfiedBy("~4.0", "4.1.6"));
    }

    [Fact]
    public void AFourPartSptVersion_IsReadAsItsFirstThree()
    {
        Assert.True(DeclaredSptRange.Accepts("~4.1.0", "4.1.6.0"));
    }

    [Theory]
    [InlineData(null, "4.1.6")]
    [InlineData("~4.1.0", null)]
    [InlineData("not a range!!", "4.1.6")]
    public void SaysNothing_WhenItCantTell(string? declared, string? spt)
    {
        Assert.Null(DeclaredSptRange.Accepts(declared, spt));
    }
}
