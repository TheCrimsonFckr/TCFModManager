using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

public class AppReleasesTests
{
    private static ModVersion V(string? version, string published, string? notes = "<p>x</p>") =>
        new() { Version = version, PublishedAt = DateTimeOffset.Parse(published), Description = notes };

    [Fact]
    public void NewestVersionNumberFirst_NotPublishDate()
    {
        var releases = AppUpdateService.ToReleases(
        [
            V("1.9.0-beta", "2026-09-02"),
            V("1.10.0-beta", "2026-09-03"),
            V("1.8.1-beta", "2026-09-05"),
        ]);

        Assert.Equal(["1.10.0-beta", "1.9.0-beta", "1.8.1-beta"], releases.Select(r => r.Version));
    }

    [Fact]
    public void UnparsableAfterParsable_BlankAndDuplicatesDropped()
    {
        var releases = AppUpdateService.ToReleases(
        [
            V("odd", "2026-11-01"),
            V("1.2.0-beta", "2026-08-01"),
            V("", "2026-08-02"),
            V("1.2.0-BETA", "2026-08-03"),
        ]);

        Assert.Equal(["1.2.0-beta", "odd"], releases.Select(r => r.Version));
    }

    [Fact]
    public void BlankNotesBecomeNull()
    {
        var release = Assert.Single(AppUpdateService.ToReleases([V("1.0.0", "2026-08-01", "  ")]));

        Assert.Null(release.Notes);
    }

    [Theory]
    [InlineData("<p><strong>Required update</strong></p><p>Fixes.</p>")]
    [InlineData("<p><strong>Required update.</strong> Older versions stop working.</p>")]
    [InlineData("<h2>Required update</h2>")]
    [InlineData("<h2>\n  required update\n</h2>")]
    [InlineData("<p>Required update<br>Fixes.</p>")]
    [InlineData("**Required update**\n\nFixes.")]
    [InlineData("Fixes.\r\n\r\n**Required update:** see below.")]
    [InlineData("## Required update\r\n\r\nFixes.")]
    [InlineData("Required update")]
    public void NotesSayingSoMakeAReleaseRequired(string notes) =>
        Assert.True(new AppRelease("2.1.0", null, notes).IsRequired);

    [Theory]
    [InlineData(null)]
    [InlineData("<p>Fixes.</p>")]
    [InlineData("<h4>Required updates.</h4><p>The app can ask for one.</p>")]
    [InlineData("<p>This is not a required update.</p>")]
    [InlineData("<p>Required update dialogs fit the screen.</p>")]
    [InlineData("<p>A <strong>required update window</strong> was cut off.</p>")]
    public void OtherNotesDoNot(string? notes) =>
        Assert.False(new AppRelease("2.1.0", null, notes).IsRequired);

    private static AppUpdateInfo Update(string running, string newest, params AppRelease[] releases) => new()
    {
        CurrentVersion = running,
        LatestVersion = newest,
        ChangeKind = SemanticVersion.Classify(running, newest),
        ModPageUrl = "https://sp-mod.com/mod/2945",
        Releases = releases,
    };

    private const string Mark = "<p><strong>Required update</strong></p>";

    [Fact]
    public void ARequiredReleaseIsNotMissedWhenANewerOrdinaryOneIsOut()
    {
        AppRelease[] releases = [new("2.2.0", null, "<p>x</p>"), new("2.1.1", null, Mark), new("2.1.0", null, "<p>x</p>")];

        Assert.True(Update("2.1.0", "2.2.0", releases).IsRequired);
        Assert.False(Update("2.1.1", "2.2.0", releases).IsRequired);
        Assert.False(Update("2.2.0", "2.2.0", releases).IsRequired);
    }

    [Fact]
    public void TheRunningVersionBeingRequiredAsksForNothing() =>
        Assert.False(Update("2.1.0", "2.1.0", new AppRelease("2.1.0", null, Mark)).IsRequired);

    [Fact]
    public void AVersionThatCannotBeReadIsNotRequired() =>
        Assert.False(Update("2.1.0", "2.1.1", new("2.1.1", null, "<p>x</p>"), new("odd", null, Mark)).IsRequired);
}
