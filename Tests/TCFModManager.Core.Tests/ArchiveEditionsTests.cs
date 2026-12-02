using Xunit;
using TCFModManager.Core.Services;

namespace TCFModManager.Core.Tests;

public sealed class ArchiveEditionsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "tcfmm-editions-" + Guid.NewGuid().ToString("N"));

    public ArchiveEditionsTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private void Put(string relative)
    {
        var path = Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
    }

    [Fact]
    public void TwoPackagesSideBySideAreEditions()
    {
        Put("FIKA.md");
        Put("INSTALL.md");
        Put("Single/BepInEx/plugins/LiveRaid/LiveRaid.dll");
        Put("Single/SPT_Runtime/user/mods/LiveRaid/package.json");
        Put("Online/BepInEx/plugins/LiveRaid/LiveRaid.dll");
        Put("Online/SPT_Runtime/user/mods/LiveRaid/package.json");

        var content = ArchiveLayout.FindContentRoot(_root);

        Assert.False(ArchiveLayout.IsRecognised(content));
        Assert.Equal(new[] { "Online", "Single" }, ArchiveLayout.Editions(content));
    }

    [Fact]
    public void EditionsAreFoundUnderAWrapperAndInsideTheirOwnWrapper()
    {
        Put("LiveRaid-1.4.16/Single/LiveRaid/BepInEx/plugins/a.dll");
        Put("LiveRaid-1.4.16/Online/plugins/a.dll");

        var content = ArchiveLayout.FindContentRoot(_root);

        Assert.Equal("LiveRaid-1.4.16", Path.GetFileName(content));
        Assert.Equal(new[] { "Online", "Single" }, ArchiveLayout.Editions(content));
    }

    [Fact]
    public void OnePackageBesideOtherFoldersIsNotEditions()
    {
        Put("Mod/BepInEx/plugins/a.dll");
        Put("Extras/readme.txt");

        Assert.Empty(ArchiveLayout.Editions(ArchiveLayout.FindContentRoot(_root)));
    }

    [Fact]
    public void NoPackageAtAllIsNotEditions()
    {
        Put("Docs/a.txt");
        Put("Pictures/a.png");

        Assert.Empty(ArchiveLayout.Editions(ArchiveLayout.FindContentRoot(_root)));
    }
}
