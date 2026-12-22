using System.Text.Json;
using TCFModManager.Core.Models;
using TCFModManager.Core.ServerMap;
using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

public class ServerMapProfilePlaylistsTests : IDisposable
{
    private const string Profile = "6ac8acae28793133fcefe63e";
    private const string Other = "6abee519842869498c34024b";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "tcfmm-playlists-" + Guid.NewGuid().ToString("N"));

    public ServerMapProfilePlaylistsTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); } catch (IOException) { }
    }

    private string Published => Path.Combine(_directory, ServerMapProfilePlaylists.FileName);

    private ModListStore Store()
    {
        var store = new ModListStore(Path.Combine(_directory, "modLists.json"));
        store.Saved += data => ServerMapProfilePlaylists.TryPublish(_directory, ServerMapProfilePlaylists.From(data));
        return store;
    }

    private Dictionary<string, string> Read()
    {
        using var written = JsonDocument.Parse(File.ReadAllText(Published));
        return written.RootElement.GetProperty("playlists").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!);
    }

    [Fact]
    public void LinkingAndUnlinkingAProfileIsPublished()
    {
        var store = Store();
        var list = new ModList { Id = Guid.NewGuid(), Name = "Fika night", CreatedAt = DateTimeOffset.UnixEpoch };
        var data = store.Load();
        data.Lists.Add(list);
        store.Save(data);
        Assert.False(File.Exists(Published));

        store.LinkProfile(Profile, list.Id);
        Assert.Equal(new Dictionary<string, string> { [Profile] = "Fika night" }, Read());

        store.LinkProfile(Profile, null);
        Assert.Empty(Read());
    }

    [Fact]
    public void ALinkToAListThatIsGoneIsLeftOut()
    {
        var list = new ModList { Id = Guid.NewGuid(), Name = "Light", CreatedAt = DateTimeOffset.UnixEpoch };
        var data = new ModListData { Lists = { list }, ProfileLinks = { new(Profile, list.Id), new(Other, Guid.NewGuid()) } };

        Assert.Equal([Profile], ServerMapProfilePlaylists.From(data).Keys);
    }

    [Fact]
    public void TheSamePlaylistsAreNotWrittenAgain()
    {
        var playlists = new Dictionary<string, string> { [Profile] = "Light" };
        ServerMapProfilePlaylists.TryPublish(_directory, playlists);
        var before = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Published, before);

        Assert.True(ServerMapProfilePlaylists.TryPublish(_directory, playlists));

        Assert.Equal(before, File.GetLastWriteTimeUtc(Published));
    }
}
