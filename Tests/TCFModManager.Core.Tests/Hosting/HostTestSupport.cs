using System.Text;
using System.Text.Json;
using TCFModManager.Core.ServerMap.Hosting;
using Xunit;

namespace TCFModManager.Core.Tests.Hosting;

[CollectionDefinition("Server map host", DisableParallelization = true)]
public sealed class ServerMapHostCollection;

public sealed class TempDirectory : IDisposable
{
    public string Path { get; } =
        System.IO.Path.Combine(System.IO.Path.GetTempPath(), "smtest-" + Guid.NewGuid().ToString("N"));

    public TempDirectory() => Directory.CreateDirectory(Path);

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

public sealed class TestClock(DateTimeOffset start)
{
    public DateTimeOffset Now { get; private set; } = start;

    public void Advance(TimeSpan by) => Now += by;

    public Func<DateTimeOffset> Func => () => Now;
}

public static class Fixture
{
    public static string Compact(JsonElement element) => JsonSerializer.Serialize(element);

    public static string Compact(string json) => Compact(JsonDocument.Parse(json).RootElement);
}

public sealed class HostDriver : IDisposable
{
    public const string Local = "192.168.1.20";
    public const string Outside = "203.0.113.9";

    private readonly TempDirectory _directory = new();

    public HostDriver(DateTimeOffset? start = null, string? profilesDirectory = null)
    {
        Clock = new TestClock(start ?? DateTimeOffset.Parse("2026-09-28T12:00:00Z"));
        Host = new ServerMapHost(_directory.Path, profilesDirectory ?? _directory.Path, now: Clock.Func);
        Key = HostKey.Current(_directory.Path);
    }

    public ServerMapHost Host { get; }

    public TestClock Clock { get; }

    public string Key { get; }

    public string ConfigDirectory => _directory.Path;

    public string File(string name) => _directory.File(name);

    public void Publish(string json) => System.IO.File.WriteAllText(File(ServedModList.PreferredFileName), json);

    public void LanOnly(bool on) =>
        System.IO.File.WriteAllText(File(HostSettings.FileName), $"{{ \"lanOnly\": {(on ? "true" : "false")} }}");

    public Reply Send(string method, string route, string? body = null, string? key = null, string? address = Local,
        params (string Name, string Value)[] headers)
    {
        var all = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (key is not null) all[HostKey.HeaderName] = key;
        foreach (var (name, value) in headers) all[name] = value;

        var split = route.IndexOf('?');
        var path = split < 0 ? route : route[..split];
        var query = split < 0 ? null : route[split..];

        var request = new HostRequest(method, "/tcfservermap" + path, query, all,
            body is null ? [] : Encoding.UTF8.GetBytes(body), address is null ? null : System.Net.IPAddress.Parse(address));

        return new Reply(Host.Handle(request));
    }

    public Reply Get(string route, bool withKey = true, string? address = Local, params (string, string)[] headers) =>
        Send("GET", route, null, withKey ? Key : null, address, headers);

    public Reply Post(string route, string body, bool withKey = true, string? address = Local) =>
        Send("POST", route, body, withKey ? Key : null, address);

    public void Dispose() => _directory.Dispose();
}

public sealed class Reply(HostResponse response)
{
    public int Status => response.StatusCode;

    public string Body => response.Body;

    public JsonElement Json => JsonDocument.Parse(response.Body).RootElement.Clone();

    public override string ToString() => $"{Status} {Body}";
}
