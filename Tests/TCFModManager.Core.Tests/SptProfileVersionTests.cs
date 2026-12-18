using System.Text.Json;
using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

public class SptProfileVersionTests
{
    [Theory]
    [InlineData("4.1.6 (40743)", "4.1.6")]
    [InlineData("4.1.0 (40743)", "4.1.0")]
    [InlineData("4.1.7", "4.1.7")]
    [InlineData("4.0.13 (39000)", "4.0.13")]
    [InlineData("", null)]
    [InlineData(null, null)]
    [InlineData("SPT unknown", null)]
    public void Reads_the_version_a_profile_was_made_on(string? saved, string? expected) =>
        Assert.Equal(expected, SptProfileVersion.Read(saved));

    [Theory]
    [InlineData("4.1.6", "4.1.7", true)]
    [InlineData("4.1.0", "4.1.7", true)]
    [InlineData("4.0.13", "4.1.7", true)]
    [InlineData("4.1.7", "4.1.7", false)]
    [InlineData("4.1.8", "4.1.7", false)]
    [InlineData("4.1.6", "4.1.6", false)]
    [InlineData(null, "4.1.7", false)]
    [InlineData("4.1.6", null, false)]
    [InlineData("4.1.6", "", false)]
    public void A_profile_is_older_when_it_was_made_on_an_earlier_release(string? profile, string? server, bool expected) =>
        Assert.Equal(expected, SptProfileVersion.IsOlderThan(profile, server));

    [Theory]
    [InlineData("""{ "info": { "id": "a", "username": "u" }, "spt": { "version": "4.1.6 (40743)", "mods": [] } }""", "4.1.6")]
    [InlineData("""{ "info": { "id": "a", "username": "u" }, "spt": { "mods": [] } }""", null)]
    [InlineData("""{ "info": { "id": "a", "username": "u" } }""", null)]
    public void A_profile_file_reports_the_version_it_was_made_on(string json, string? expected)
    {
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(expected, SptLocalProfiles.FromJson(doc.RootElement)!.MadeOnVersion);
    }

    [Theory]
    [InlineData("""{ "username": "u", "profileId": "a", "sptData": { "version": "4.1.6 (40743)", "mods": [] } }""", "4.1.6")]
    [InlineData("""{ "username": "u", "profileId": "a", "sptData": { "mods": [] } }""", null)]
    [InlineData("""{ "username": "u", "profileId": "a" }""", null)]
    public void A_launcher_route_profile_reports_the_version_it_was_made_on(string json, string? expected) =>
        Assert.Equal(expected, JsonSerializer.Deserialize<SptMiniProfile>(json)!.SavedVersion);
}
