using TCFModManager.Core.SpModApi;
using Xunit;

namespace TCFModManager.Core.Tests;

public class SpModPicturesTests
{
    [Theory]
    [InlineData("https://files.sp-mod.com/mods/76.jpg")]
    [InlineData("https://FILES.SP-MOD.COM/profile-photos/a.png")]
    [InlineData("https://sp-mod.com/images/a.png")]
    [InlineData("not a url")]
    [InlineData("")]
    [InlineData(null)]
    public void NotAskedFor(string? url) => Assert.False(SpModPictures.CanLoad(url));

    [Theory]
    [InlineData("https://i.imgur.com/YIDLOwM_d.png")]
    [InlineData("https://notsp-mod.com/a.png")]
    [InlineData("https://sp-mod.com.example.org/a.png")]
    public void OtherHostsStillLoad(string url) => Assert.True(SpModPictures.CanLoad(url));
}
