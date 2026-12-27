using TCFModManager.Core.ServerMap.Hosting;
using Xunit;

namespace TCFModManager.Core.Tests.Hosting;

[Collection("Server map host")]
public class ServedModListTests
{
    private const string Minimal = "{ \"list\": { \"name\": \"Mine\", \"revision\": 3, \"entries\": [ {}, {} ] } }";

    [Fact]
    public void Nothing_published_is_null()
    {
        using var dir = new TempDirectory();

        Assert.Null(ServedModList.Current(dir.Path));
        Assert.Null(ServedModList.Current(Path.Combine(dir.Path, "missing")));
    }

    [Fact]
    public void The_preferred_name_wins_over_other_lists()
    {
        using var dir = new TempDirectory();
        File.WriteAllText(dir.File("other.tcfmodlist"), Minimal);
        File.WriteAllText(dir.File(ServedModList.PreferredFileName), Minimal);

        Assert.Equal(dir.File(ServedModList.PreferredFileName), ServedModList.Find(dir.Path));
    }

    [Fact]
    public void A_single_list_under_any_name_is_published()
    {
        using var dir = new TempDirectory();
        File.WriteAllText(dir.File("Zero to Hero.tcfmodlist"), Minimal);

        Assert.Equal(dir.File("Zero to Hero.tcfmodlist"), ServedModList.Find(dir.Path));
    }

    [Fact]
    public void Two_lists_and_no_preferred_name_publishes_neither()
    {
        using var dir = new TempDirectory();
        File.WriteAllText(dir.File("a.tcfmodlist"), Minimal);
        File.WriteAllText(dir.File("b.tcfmodlist"), Minimal);

        Assert.Null(ServedModList.Find(dir.Path));
    }

    [Fact]
    public void The_file_is_kept_byte_for_byte()
    {
        using var dir = new TempDirectory();
        var path = dir.File(ServedModList.PreferredFileName);
        File.WriteAllText(path, Minimal);

        var read = ServedModList.ReadFrom(path)!;

        Assert.Equal(Minimal, read.Json);
        Assert.Equal("Mine", read.Name);
        Assert.Equal(3, read.Revision);
        Assert.Equal(2, read.EntryCount);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{ }")]
    [InlineData("{ \"list\": [] }")]
    [InlineData("{ \"list\": { \"entries\": [] } }")]
    [InlineData("{ \"list\": { \"name\": ")]
    public void Anything_that_is_not_a_list_is_not_published(string json)
    {
        using var dir = new TempDirectory();
        var path = dir.File(ServedModList.PreferredFileName);
        File.WriteAllText(path, json);

        Assert.Null(ServedModList.ReadFrom(path));
    }

    [Fact]
    public void A_list_with_no_revision_is_revision_one()
    {
        using var dir = new TempDirectory();
        var path = dir.File(ServedModList.PreferredFileName);
        File.WriteAllText(path, "{ \"list\": { \"name\": \"Mine\" } }");

        Assert.Equal(1, ServedModList.ReadFrom(path)!.Revision);
    }

    [Theory]
    [InlineData("1.5")]
    [InlineData("99999999999")]
    [InlineData("1e400")]
    [InlineData("\"7\"")]
    [InlineData("null")]
    public void A_revision_that_cannot_be_read_is_left_out(string revision)
    {
        using var server = new HostDriver();
        server.Publish(Minimal.Replace("\"revision\": 3", $"\"revision\": {revision}"));

        var hello = server.Get("/hello");

        Assert.Equal(200, hello.Status);
        Assert.True(hello.Json.GetProperty("hasList").GetBoolean());
        Assert.Equal("Mine", hello.Json.GetProperty("listName").GetString());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, hello.Json.GetProperty("listRevision").ValueKind);
        Assert.Equal(200, server.Get("/list").Status);
    }

    [Fact]
    public void A_list_with_no_name_and_a_bad_revision_is_not_published()
    {
        using var dir = new TempDirectory();
        var path = dir.File(ServedModList.PreferredFileName);
        File.WriteAllText(path, "{ \"list\": { \"revision\": 1.5, \"entries\": [] } }");

        Assert.Null(ServedModList.ReadFrom(path));
    }

    [Fact]
    public void A_republished_list_is_read_again()
    {
        using var dir = new TempDirectory();
        var path = dir.File(ServedModList.PreferredFileName);
        File.WriteAllText(path, Minimal);
        Assert.Equal(3, ServedModList.Current(dir.Path)!.Revision);

        File.WriteAllText(path, Minimal.Replace("\"revision\": 3", "\"revision\": 4"));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));

        Assert.Equal(4, ServedModList.Current(dir.Path)!.Revision);
    }

    [Fact]
    public void Unpublishing_is_seen_straight_away()
    {
        using var dir = new TempDirectory();
        File.WriteAllText(dir.File(ServedModList.PreferredFileName), Minimal);
        Assert.NotNull(ServedModList.Current(dir.Path));

        File.Delete(dir.File(ServedModList.PreferredFileName));

        Assert.Null(ServedModList.Current(dir.Path));
    }
}
