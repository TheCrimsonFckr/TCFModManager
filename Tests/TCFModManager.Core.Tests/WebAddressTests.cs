using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

public class WebAddressTests
{
    [Theory]
    [InlineData("https://sp-mod.com/mod/791/sain")]
    [InlineData("http://127.0.0.1:6969/gravity/")]
    [InlineData("HTTPS://discord.com/invite/x")]
    public void A_web_page_can_be_opened(string url) => Assert.True(WebAddress.IsWeb(url));

    [Theory]
    [InlineData(@"\\evil.example\share\run.exe")]
    [InlineData(@"C:\Windows\System32\calc.exe")]
    [InlineData("file:///C:/Windows/System32/calc.exe")]
    [InlineData("ms-settings:about")]
    [InlineData("javascript:alert(1)")]
    [InlineData("calc.exe")]
    [InlineData("/mod/791")]
    [InlineData("")]
    [InlineData(null)]
    public void Anything_else_cannot(string? url) => Assert.False(WebAddress.IsWeb(url));
}
