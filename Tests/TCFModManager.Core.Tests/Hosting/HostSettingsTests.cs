using TCFModManager.Core.ServerMap.Hosting;
using Xunit;

namespace TCFModManager.Core.Tests.Hosting;

[Collection("Server map host")]
public class HostSettingsTests
{
    private static void Write(TempDirectory dir, string json, int minutesAhead)
    {
        var path = dir.File(HostSettings.FileName);
        File.WriteAllText(path, json);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(minutesAhead));
    }

    [Fact]
    public void No_file_means_the_defaults()
    {
        using var dir = new TempDirectory();

        Assert.False(HostSettings.Current(dir.Path).LanOnly);
    }

    [Theory]
    [InlineData("{ \"lanOnly\": true }")]
    [InlineData("{ \"LanOnly\": true }")]
    [InlineData("{ \"LANONLY\": true, \"somethingElse\": 3 }")]
    public void LanOnly_is_read_whatever_the_case(string json)
    {
        using var dir = new TempDirectory();
        Write(dir, json, 1);

        Assert.True(HostSettings.Current(dir.Path).LanOnly);
    }

    [Fact]
    public void A_change_is_picked_up_without_a_restart()
    {
        using var dir = new TempDirectory();
        Write(dir, "{ \"lanOnly\": false }", 1);
        Assert.False(HostSettings.Current(dir.Path).LanOnly);

        Write(dir, "{ \"lanOnly\": true }", 2);

        Assert.True(HostSettings.Current(dir.Path).LanOnly);
    }

    [Fact]
    public void A_file_broken_by_hand_keeps_the_last_good_read()
    {
        using var dir = new TempDirectory();
        Write(dir, "{ \"lanOnly\": true }", 1);
        Assert.True(HostSettings.Current(dir.Path).LanOnly);

        Write(dir, "{ \"lanOnly\": tru", 2);

        Assert.True(HostSettings.Current(dir.Path).LanOnly);
    }

    [Theory]
    [InlineData("{ \"lanOnly\": true, ")]
    [InlineData("{ \"lanOnly\": \"true\" }")]
    [InlineData("{ \"lanOnly\": null }")]
    [InlineData("null")]
    [InlineData("not json")]
    [InlineData("")]
    public void A_file_never_readable_means_every_switch_is_on(string json)
    {
        using var dir = new TempDirectory();
        Write(dir, json, 1);

        var settings = HostSettings.Current(dir.Path);

        Assert.True(settings.LanOnly);
        Assert.True(settings.HideOtherProfiles);
        Assert.True(settings.ProtectOtherProfiles);
    }

    [Fact]
    public void A_file_that_turns_up_unreadable_means_on_though_there_was_none_before()
    {
        using var dir = new TempDirectory();
        Assert.False(HostSettings.Current(dir.Path).LanOnly);

        Write(dir, "{ \"lanOnly\": tru", 1);

        Assert.True(HostSettings.Current(dir.Path).LanOnly);
    }

    [Fact]
    public void Putting_an_unreadable_file_right_takes_effect_straight_away()
    {
        using var dir = new TempDirectory();
        Write(dir, "{ \"lanOnly\": fals", 1);
        Assert.True(HostSettings.Current(dir.Path).LanOnly);

        Write(dir, "{ \"lanOnly\": false }", 2);

        Assert.False(HostSettings.Current(dir.Path).LanOnly);
    }

    [Fact]
    public void A_switch_that_is_not_in_the_file_is_off()
    {
        using var dir = new TempDirectory();
        Write(dir, "{ \"lanOnly\": true }", 1);

        Assert.False(HostSettings.Current(dir.Path).HideOtherProfiles);
    }

    [Fact]
    public void Deleting_the_file_turns_it_back_off()
    {
        using var dir = new TempDirectory();
        Write(dir, "{ \"lanOnly\": true }", 1);
        Assert.True(HostSettings.Current(dir.Path).LanOnly);

        File.Delete(dir.File(HostSettings.FileName));

        Assert.False(HostSettings.Current(dir.Path).LanOnly);
    }
}
