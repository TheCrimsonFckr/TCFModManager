using System.Text.Json;
using TCFModManager.Core.Services;
using Xunit;
using static TCFModManager.Core.Tests.PausingSpMod;

namespace TCFModManager.Core.Tests;

// OPEN-102 S9: data from before v1.32.0-beta has to go through v1.37.1-beta.
public sealed class SteppedUpdateTests : IDisposable
{
    private readonly string _data = Directory.CreateTempSubdirectory("tcfmm-step").FullName;

    public void Dispose() => Directory.Delete(_data, recursive: true);

    private void Has(params string[] files)
    {
        foreach (var file in files) File.WriteAllText(Path.Combine(_data, file), "[]");
    }

    [Theory]
    [InlineData("installed-mods.json")]
    [InlineData("mod_lists.json")]
    [InlineData("mod_groups.json")]
    [InlineData("mod_notes.json")]
    [InlineData("mod-links.json")]
    public void AnyOfTheUsersFilesUnderItsOldNameNeedsTheStep(string old)
    {
        Has(old, "settings.json");

        Assert.True(SteppedUpdate.IsNeeded(_data, null));
        Assert.True(SteppedUpdate.IsNeeded(_data, "1.31.1-beta"));
    }

    [Theory]
    [InlineData("1.32.0-beta")]
    [InlineData("1.37.1-beta")]
    [InlineData("2.0.3")]
    [InlineData("2.1.0")]
    public void OnceANewerBuildHasRunItIsNotAskedAgain(string lastRun)
    {
        Has("installed-mods.json");

        Assert.False(SteppedUpdate.IsNeeded(_data, lastRun));
    }

    [Fact]
    public void AFreshInstallGoesStraightIn() => Assert.False(SteppedUpdate.IsNeeded(_data, null));

    [Fact]
    public void AnAppFolderWithNoDataYetGoesStraightIn() =>
        Assert.False(SteppedUpdate.IsNeeded(Path.Combine(_data, "none"), null));

    [Fact]
    public void OnlyACacheUnderItsOldNameIsNotWorthTheStep()
    {
        Has("mod_cache.json", "spt_versions.json");

        Assert.False(SteppedUpdate.IsNeeded(_data, "1.31.1-beta"));
    }

    [Fact]
    public void AFileThatHasItsNewNameAsWellWouldNotBeRenamed()
    {
        Has("installed-mods.json", "installedMods.json");
        Assert.False(SteppedUpdate.IsNeeded(_data, null));

        Has("mod_lists.json");
        Assert.True(SteppedUpdate.IsNeeded(_data, null));
    }

    // ---- finding the build to go through ----

    private static HttpResponseMessage Versions(params string[] versions) => Json(JsonSerializer.Serialize(new
    {
        success = true,
        data = versions.Select((v, i) => new { id = i + 1, version = v, link = "https://sp-mod.com/mod/download/2945/x/" + v, content_length = 5 }),
        meta = new { current_page = 1, last_page = 1 },
    }));

    [Fact]
    public async Task AnOlderVersionIsFoundWithItsDownload()
    {
        var spMod = new PausingSpMod(() => Versions(SteppedUpdate.Version));

        var update = await new AppUpdateService(spMod.Client).FindAsync(SteppedUpdate.Version);

        Assert.Equal(SteppedUpdate.Version, update!.LatestVersion);
        Assert.Equal("https://sp-mod.com/mod/download/2945/x/1.37.1-beta", update.DownloadUrl);
        Assert.Contains("filter[version]=1.37.1-beta", Assert.Single(spMod.Asked));
    }

    [Fact]
    public async Task AnotherVersionIsNeverPutInItsPlace()
    {
        var spMod = new PausingSpMod(() => Versions("1.37.1", "1.37.0-beta"));

        Assert.Null(await new AppUpdateService(spMod.Client).FindAsync(SteppedUpdate.Version));
    }

    // ---- a swap that didn't go in ----

    [Fact]
    public void TheVersionOfAFailedSwapIsStillThereAtTheNextStart()
    {
        Assert.Null(AppUpdateInstaller.ReadPending(_data));

        AppUpdateInstaller.MarkPending(_data, SteppedUpdate.Version);
        File.WriteAllText(Path.Combine(_data, "outcome.txt"), "copy-failed");

        Assert.Equal(SteppedUpdate.Version, AppUpdateInstaller.ReadPending(_data));
    }
}
