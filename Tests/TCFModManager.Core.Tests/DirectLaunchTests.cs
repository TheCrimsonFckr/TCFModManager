using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

//
// Starting the game without SPT's launcher (SptDirectLaunch, SptLauncherApi). The server is a
// fake that answers the launcher routes the way SPT 4.1.6's does: zlib-wrapped JSON, { "Response" },
// lower-case profile fields (SP-Tushonka server-csharp 4.1.6, LauncherV2Callbacks).
//
public class DirectLaunchTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "tcfmm-direct-" + Guid.NewGuid().ToString("N"));
    private readonly string _game;
    private readonly string _server;

    public DirectLaunchTests()
    {
        _game = Path.Combine(_root, "Game");
        _server = Path.Combine(_game, "SPT_Runtime");
        Directory.CreateDirectory(_server);
        File.WriteAllText(Path.Combine(_game, "EscapeFromTarkov.exe"), "game");
        File.WriteAllText(Path.Combine(_server, "SPT.Server.exe"), "server");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string Game(string relative) => Path.Combine(_game, relative.Replace('/', Path.DirectorySeparatorChar));

    private void Write(string full, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    // ---- the fake server -----------------------------------------------------------------------

    private sealed class FakeServer : HttpMessageHandler
    {
        public string Version = "4.1.6";
        public bool HasProfile = true;
        public bool WipeAllowed = true;
        public bool Invalid;
        public bool PlainJson;
        public List<SptBundleEntry> Bundles = [];
        public Dictionary<string, byte[]> BundleFiles = [];
        public List<(string Method, string Path, string? Body)> Calls = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            string? body = request.Content is null ? null : SptLauncherApi.Decompress(await request.Content.ReadAsByteArrayAsync(ct));
            lock (Calls) Calls.Add((request.Method.Method, Uri.UnescapeDataString(path), body));

            if (path.StartsWith(SptLauncherApi.BundleFilePath))
            {
                var name = Uri.UnescapeDataString(path[SptLauncherApi.BundleFilePath.Length..]);
                return BundleFiles.TryGetValue(name, out var bytes)
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }
                    : new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            object? answer = path switch
            {
                SptLauncherApi.PingPath => new { Response = "Pong!" },
                SptLauncherApi.VersionPath => new { Response = Version },
                SptLauncherApi.LoginPath => new { Response = HasProfile },
                SptLauncherApi.WipePath => new { Response = WipeAllowed, Profiles = Array.Empty<object>() },
                SptLauncherApi.BundlesPath => Bundles,
                SptLauncherApi.ProfilesPath => new
                {
                    Response = new[] { new { username = "trap", nickname = "Trap", side = "Usec", currlvl = 64, profileId = "6abee519842869498c34024b", edition = "SPT Developer", wipe = false, invalidOrUnloadableProfile = Invalid } },
                },
                _ => null,
            };

            return answer is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(PlainJson ? JsonSerializer.SerializeToUtf8Bytes(answer) : SptLauncherApi.Compress(JsonSerializer.Serialize(answer))) };
        }
    }

    private static readonly SptMiniProfile Trap = new() { Username = "trap", ProfileId = "6abee519842869498c34024b", Edition = "SPT Developer" };

    // Real versioned assemblies standing in for SPT's core plugin: a 3.x one for the 4.1 line's
    // spt-core.dll, and .NET's own for 5.0's SPTushonka.Core.dll.
    private static readonly string Core4 = typeof(SemanticVersioning.Range).Assembly.Location;
    private static readonly string Core5 = typeof(object).Assembly.Location;

    private static string VersionOf(string dll)
    {
        var info = FileVersionInfo.GetVersionInfo(dll);
        return $"{info.FileMajorPart}.{info.FileMinorPart}.{info.FileBuildPart}";
    }

    // The core plugin in place, and the server saying that same version.
    private (FakeServer Server, SptDirectLaunch Launch, List<ProcessStartInfo> Started, List<(string Delta, string Source, string Target)> Patched) Setup(bool spt5 = false)
    {
        var core = spt5 ? Core5 : Core4;
        var plugin = Game(spt5 ? "BepInEx/plugins/sptushonka/SPTushonka.Core.dll" : "BepInEx/plugins/spt/spt-core.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(plugin)!);
        File.Copy(core, plugin);

        var server = new FakeServer { Version = VersionOf(core), PlainJson = spt5 };
        var api = new SptLauncherApi("127.0.0.1:6969", server);
        var started = new List<ProcessStartInfo>();
        var patched = new List<(string, string, string)>();
        Directory.CreateDirectory(Path.Combine(_server, "SPT_Data", "Launcher", "Patches"));

        var launch = new SptDirectLaunch(_game, _server, api)
        {
            StartProcess = started.Add,
            ApplyPatch = (delta, source, target, _) =>
            {
                patched.Add((delta, source, target));
                File.WriteAllText(target, "patched from " + File.ReadAllText(source));
                return Task.CompletedTask;
            },
            PatchSourceSize = SizeInDelta,
        };

        return (server, launch, started, patched);
    }

    // A test delta is the text of the file it was made from.
    private static long SizeInDelta(string delta) => new FileInfo(delta).Length;

    // ---- versions and addresses ----------------------------------------------------------------

    [Theory]
    [InlineData("4.1.6", DirectLaunchSupport.Supported)]
    [InlineData("4.1.3", DirectLaunchSupport.Supported)]
    [InlineData("4.1.7", DirectLaunchSupport.Supported)]
    [InlineData("4.1.8", DirectLaunchSupport.NewerUntested)]
    [InlineData("4.1.2", DirectLaunchSupport.Unsupported)]   // no bundle step yet
    [InlineData("4.0.13", DirectLaunchSupport.Unsupported)]  // its launcher checks game ownership
    [InlineData("4.2.0", DirectLaunchSupport.Unsupported)]
    [InlineData("5.0.0", DirectLaunchSupport.Supported)]
    [InlineData("5.0.1", DirectLaunchSupport.NewerUntested)]
    [InlineData("5.1.0", DirectLaunchSupport.Unsupported)]
    [InlineData(null, DirectLaunchSupport.Unsupported)]
    public void Only_SPT_4_1_from_4_1_3_and_5_0_are_started_directly(string? version, DirectLaunchSupport expected) =>
        Assert.Equal(expected, SptDirectLaunch.Support(version));

    [Theory]
    [InlineData("4.1.8", "4.1.7")]
    [InlineData("5.0.1", "5.0.0")]
    [InlineData("5.1.0", null)]
    public void The_release_checked_against_is_the_one_on_the_same_line(string version, string? expected) =>
        Assert.Equal(expected, SptDirectLaunch.TestedUpTo(version));

    [Theory]
    [InlineData("""{ "ip": "127.0.0.1", "port": 6969 }""", "127.0.0.1:6969")]
    [InlineData("""{ "ip": "0.0.0.0", "port": 7000 }""", "127.0.0.1:7000")]
    [InlineData("""{ "ip": "192.168.1.20", "port": 6969 }""", "192.168.1.20:6969")]
    [InlineData("""{ "port": 6970 }""", "127.0.0.1:6970")]
    [InlineData("{ // a comment\n \"ip\": \"::\", \"port\": 6969, }", "127.0.0.1:6969")]
    public void The_server_address_is_read_from_its_http_json(string json, string expected)
    {
        Write(Path.Combine(_server, "SPT_Data", "configs", "http.json"), json);
        Assert.Equal(expected, SptDirectLaunch.ServerAddress(Path.Combine(_server, "SPT.Server.exe")));
    }

    [Fact]
    public void With_no_http_json_it_is_SPTs_default() =>
        Assert.Equal("127.0.0.1:6969", SptDirectLaunch.ServerAddress(Path.Combine(_server, "SPT.Server.exe")));

    [Fact]
    public void The_game_arguments_are_the_launchers() =>
        Assert.Equal(
            "-force-gfx-jobs native -token=6abee519842869498c34024b -config={'BackendUrl':'https://127.0.0.1:6969','Version':'live','MatchingVersion':'live'}",
            SptDirectLaunch.GameArguments("6abee519842869498c34024b", "127.0.0.1:6969"));

    // ---- the server's routes -------------------------------------------------------------------

    [Fact]
    public void Bodies_are_zlib_both_ways_and_plain_text_reads_as_it_is()
    {
        var packed = SptLauncherApi.Compress("""{"username":"trap"}""");
        Assert.Equal(0x78, packed[0]);
        Assert.Equal("""{"username":"trap"}""", SptLauncherApi.Decompress(packed));
        Assert.Equal("not found", SptLauncherApi.Decompress(Encoding.UTF8.GetBytes("not found")));
    }

    [Fact]
    public async Task Profiles_ping_and_login_read_the_servers_answers()
    {
        var server = new FakeServer();
        using var api = new SptLauncherApi("127.0.0.1:6969", server);

        Assert.True(await api.PingAsync());
        var profile = Assert.Single(await api.ProfilesAsync());
        Assert.Equal(("trap", "Trap", 64, "Usec", "6abee519842869498c34024b"), (profile.Username, profile.Nickname, profile.Level, profile.Side, profile.ProfileId));
        Assert.True(await api.LoginAsync("trap"));

        var login = server.Calls.Single(c => c.Path == SptLauncherApi.LoginPath);
        Assert.Equal("PUT", login.Method);
        Assert.Equal("""{"username":"trap"}""", login.Body);
    }

    [Fact]
    public void Only_this_machines_addresses_count_as_local()
    {
        Assert.True(SptLauncherApi.IsThisMachine(IPAddress.Loopback));
        Assert.True(SptLauncherApi.IsThisMachine(IPAddress.IPv6Loopback));
        Assert.False(SptLauncherApi.IsThisMachine(IPAddress.Parse("203.0.113.7")));
    }

    // ---- the steps -----------------------------------------------------------------------------

    [Fact]
    public async Task A_start_cleans_up_as_the_launcher_does_and_keeps_what_it_is_told_to()
    {
        var (_, launch, started, _) = Setup();
        Write(Game("BattlEye/BEClient_x64.dll"), "be");
        Write(Game("ConsistencyInfo"), "ci");
        Write(Game("UnityCrashHandler64.exe"), "uch");
        Write(Game("EscapeFromTarkov_Data/Plugins/x86_64/hwecho.dll"), "hw");
        Write(Game("Logs/log_2026.10.03_14-38-17_0.16.9.5.40743/errors.log"), "an error");
        var keep = Path.Combine(_root, "Kept");

        var result = await launch.RunAsync(Trap, new DirectLaunchOptions
        {
            ExcludeFromCleanup = ["ConsistencyInfo", "hwecho.dll"],
            KeepGameLogsIn = keep,
        }, null, default);

        Assert.True(result.Started);
        Assert.False(Directory.Exists(Game("BattlEye")));
        Assert.False(File.Exists(Game("UnityCrashHandler64.exe")));
        Assert.False(Directory.Exists(Game("Logs")));
        Assert.True(File.Exists(Game("ConsistencyInfo")));                                   // excluded
        Assert.False(File.Exists(Game("EscapeFromTarkov_Data/Plugins/x86_64/hwecho.dll")));  // never excludable
        Assert.Equal("an error", File.ReadAllText(Path.Combine(keep, "log_2026.10.03_14-38-17_0.16.9.5.40743", "errors.log")));
        Assert.Single(started);
    }

    [Theory]
    [InlineData("6abee519842869498c34024b -window-mode windowed")]
    [InlineData("6abee519842869498c34024b\" -x")]
    [InlineData("6abee519842869498c34024b\n")]
    [InlineData("trap")]
    [InlineData("")]
    public async Task A_profile_id_spt_does_not_make_never_reaches_the_game(string id)
    {
        var (server, launch, started, _) = Setup();
        Write(Game("ConsistencyInfo"), "ci");

        var result = await launch.RunAsync(Trap with { ProfileId = id }, new DirectLaunchOptions { Wipe = true }, null, default);

        Assert.Equal(DirectLaunchProblem.BadProfileId, result.Problem);
        Assert.Empty(started);
        Assert.Empty(server.Calls);
        Assert.True(File.Exists(Game("ConsistencyInfo")));
    }

    [Fact]
    public async Task Patches_put_the_backups_back_then_patch_from_them()
    {
        var (_, launch, _, patched) = Setup();
        var patchDir = Path.Combine(_server, "SPT_Data", "Launcher", "Patches", "SPT-core", "EscapeFromTarkov_Data", "Managed");
        Write(Path.Combine(patchDir, "Assembly-CSharp.dll.delta"), "original");
        Write(Game("EscapeFromTarkov_Data/Managed/Assembly-CSharp.dll"), "patched last time");
        Write(Game("EscapeFromTarkov_Data/Managed/Assembly-CSharp.dll.spt-bak"), "original");
        Write(Game("SomeMod/Other.dll"), "modded");
        Write(Game("SomeMod/Other.dll.spt-bak"), "other original");

        var result = await launch.RunAsync(Trap, new DirectLaunchOptions(), null, default);

        Assert.True(result.Started);
        var (_, source, _) = Assert.Single(patched);
        Assert.EndsWith("Assembly-CSharp.dll.spt-bak", source);
        Assert.Equal("patched from original", File.ReadAllText(Game("EscapeFromTarkov_Data/Managed/Assembly-CSharp.dll")));
        Assert.Equal("other original", File.ReadAllText(Game("SomeMod/Other.dll")));                 // every backup goes back
        Assert.False(File.Exists(Game("EscapeFromTarkov_Data/Managed/Assembly-CSharp.dll.spt-new")));
    }

    [Fact]
    public async Task A_file_with_no_backup_yet_gets_one_before_it_is_patched()
    {
        var (_, launch, _, _) = Setup();
        Write(Path.Combine(_server, "SPT_Data", "Launcher", "Patches", "SPT-core", "EscapeFromTarkov_Data", "Managed", "Assembly-CSharp.dll.delta"), "fresh from the game");
        Write(Game("EscapeFromTarkov_Data/Managed/Assembly-CSharp.dll"), "fresh from the game");

        await launch.RunAsync(Trap, new DirectLaunchOptions(), null, default);

        Assert.Equal("fresh from the game", File.ReadAllText(Game("EscapeFromTarkov_Data/Managed/Assembly-CSharp.dll.spt-bak")));
        Assert.Equal("patched from fresh from the game", File.ReadAllText(Game("EscapeFromTarkov_Data/Managed/Assembly-CSharp.dll")));
    }

    [Fact]
    public async Task A_patch_that_fails_leaves_the_file_as_it_was_and_starts_nothing()
    {
        var (_, launch, started, _) = Setup();
        Write(Path.Combine(_server, "SPT_Data", "Launcher", "Patches", "SPT-core", "a.dll.delta"), "original");
        Write(Game("a.dll"), "patched before");
        Write(Game("a.dll.spt-bak"), "original");
        var failing = new SptDirectLaunch(_game, _server, new SptLauncherApi("127.0.0.1:6969", new FakeServer { Version = VersionOf(Core4) }))
        {
            StartProcess = started.Add,
            ApplyPatch = (_, _, target, _) =>
            {
                File.WriteAllText(target, "half");
                throw new InvalidDataException("bad delta");
            },
            PatchSourceSize = SizeInDelta,
        };

        var result = await failing.RunAsync(Trap, new DirectLaunchOptions(), null, default);

        Assert.Equal(DirectLaunchProblem.PatchFailed, result.Problem);
        Assert.Equal("patched before", File.ReadAllText(Game("a.dll")));   // not half a patch
        Assert.Equal("original", File.ReadAllText(Game("a.dll.spt-bak")));
        Assert.False(File.Exists(Game("a.dll.spt-new")));
        Assert.Empty(started);
    }

    [Fact]
    public async Task A_backup_from_before_a_game_update_is_replaced_by_the_new_game_file()
    {
        var (_, launch, started, _) = Setup();
        Write(Path.Combine(_server, "SPT_Data", "Launcher", "Patches", "SPT-core", "GameAssembly.dll.delta"), "the new game");
        Write(Game("GameAssembly.dll"), "the new game");
        Write(Game("GameAssembly.dll.spt-bak"), "old game");
        File.SetAttributes(Game("GameAssembly.dll"), FileAttributes.ReadOnly);
        File.SetAttributes(Game("GameAssembly.dll.spt-bak"), FileAttributes.ReadOnly);

        Assert.True((await launch.RunAsync(Trap, new DirectLaunchOptions(), null, default)).Started);

        Assert.Equal("the new game", File.ReadAllText(Game("GameAssembly.dll.spt-bak")));
        Assert.Equal("patched from the new game", File.ReadAllText(Game("GameAssembly.dll")));
        Assert.Single(started);
    }

    [Fact]
    public async Task A_game_file_from_another_game_version_is_said_and_left_alone()
    {
        var (_, launch, started, patched) = Setup();
        Write(Path.Combine(_server, "SPT_Data", "Launcher", "Patches", "SPT-core", "GameAssembly.dll.delta"), "the game SPT needs");
        Write(Game("GameAssembly.dll"), "another game");

        var result = await launch.RunAsync(Trap, new DirectLaunchOptions(), null, default);

        Assert.Equal((DirectLaunchProblem.WrongGameVersion, "GameAssembly.dll"), (result.Problem, result.Detail));
        Assert.Equal("another game", File.ReadAllText(Game("GameAssembly.dll")));
        Assert.Empty(patched);
        Assert.Empty(started);
    }

    [Fact]
    public async Task No_patch_folder_stops_the_start()
    {
        var (_, launch, started, _) = Setup();
        Directory.Delete(Path.Combine(_server, "SPT_Data", "Launcher", "Patches"));

        var result = await launch.RunAsync(Trap, new DirectLaunchOptions(), null, default);

        Assert.Equal(DirectLaunchProblem.PatchFailed, result.Problem);
        Assert.Empty(started);
    }

    [Fact]
    public async Task A_version_mismatch_stops_before_anything_is_touched()
    {
        var (server, launch, started, _) = Setup();
        server.Version = "4.1.6 - BLEEDINGEDGE";
        Write(Game("BattlEye/x.dll"), "be");

        var result = await launch.RunAsync(Trap, new DirectLaunchOptions(), null, default);

        Assert.Equal(DirectLaunchProblem.VersionMismatch, result.Problem);
        Assert.Equal("4.1.6", result.ServerVersion);
        Assert.True(Directory.Exists(Game("BattlEye")));
        Assert.Empty(started);
    }

    [Fact]
    public async Task A_missing_spt_core_dll_is_said()
    {
        var (_, launch, _, _) = Setup();
        File.Delete(Game("BepInEx/plugins/spt/spt-core.dll"));

        var result = await launch.RunAsync(Trap, new DirectLaunchOptions(), null, default);

        Assert.Equal((DirectLaunchProblem.CoreDllMissing, Path.Combine("BepInEx", "plugins", "spt", "spt-core.dll")), (result.Problem, result.Detail));
    }

    // ---- SPT 5.0 -------------------------------------------------------------------------------

    [Fact]
    public async Task On_5_0_the_game_starts_with_SPTushonkas_core_plugin_and_patches()
    {
        var (_, launch, started, patched) = Setup(spt5: true);
        var patchDir = Path.Combine(_server, "SPT_Data", "Launcher", "Patches", "SPT-core");
        Write(Path.Combine(patchDir, "GameAssembly.dll.delta"), "the game");
        Write(Path.Combine(patchDir, "EscapeFromTarkov_Data", "il2cpp_data", "Metadata", "global-metadata.dat.delta"), "its metadata");
        Write(Game("GameAssembly.dll"), "the game");
        Write(Game("EscapeFromTarkov_Data/il2cpp_data/Metadata/global-metadata.dat"), "its metadata");

        var result = await launch.RunAsync(Trap, new DirectLaunchOptions(), null, default);

        Assert.True(result.Started);
        Assert.Equal(2, patched.Count);
        Assert.Equal("patched from the game", File.ReadAllText(Game("GameAssembly.dll")));
        Assert.Equal("patched from its metadata", File.ReadAllText(Game("EscapeFromTarkov_Data/il2cpp_data/Metadata/global-metadata.dat")));
        Assert.Single(started);
    }

    [Fact]
    public async Task On_5_0_a_core_plugin_that_is_missing_or_another_version_is_named()
    {
        var (server, launch, started, _) = Setup(spt5: true);
        server.Version = "5.0.0";

        var mismatch = await launch.RunAsync(Trap, new DirectLaunchOptions(), null, default);
        Assert.Equal((DirectLaunchProblem.VersionMismatch, "SPTushonka.Core.dll", "5.0.0"), (mismatch.Problem, mismatch.Detail, mismatch.ServerVersion));

        File.Delete(Game("BepInEx/plugins/sptushonka/SPTushonka.Core.dll"));

        var missing = await launch.RunAsync(Trap, new DirectLaunchOptions(), null, default);
        Assert.Equal((DirectLaunchProblem.CoreDllMissing, Path.Combine("BepInEx", "plugins", "sptushonka", "SPTushonka.Core.dll")), (missing.Problem, missing.Detail));
        Assert.Empty(started);
    }

    [Fact]
    public async Task On_5_0_an_invalid_profile_is_one_the_server_could_not_read()
    {
        var (server, launch, started, _) = Setup(spt5: true);
        server.Invalid = true;

        Assert.Equal(DirectLaunchProblem.ProfileUnreadable, (await launch.RunAsync(Trap, new DirectLaunchOptions(), null, default)).Problem);
        Assert.Empty(started);
    }

    [Fact]
    public async Task A_profile_the_server_does_not_have_is_said()
    {
        var (server, launch, started, _) = Setup();
        server.HasProfile = false;

        Assert.Equal(DirectLaunchProblem.NoSuchProfile, (await launch.RunAsync(Trap, new DirectLaunchOptions(), null, default)).Problem);
        Assert.Empty(started);
    }

    [Fact]
    public async Task A_wipe_is_asked_for_with_the_profiles_edition_and_a_refusal_stops()
    {
        var (server, launch, started, _) = Setup();
        Assert.True((await launch.RunAsync(Trap, new DirectLaunchOptions { Wipe = true }, null, default)).Started);
        Assert.Equal("""{"username":"trap","edition":"SPT Developer"}""", server.Calls.Single(c => c.Path == SptLauncherApi.WipePath).Body);

        server.WipeAllowed = false;
        started.Clear();
        Assert.Equal(DirectLaunchProblem.WipeRefused, (await launch.RunAsync(Trap, new DirectLaunchOptions { Wipe = true }, null, default)).Problem);
        Assert.Empty(started);
    }

    [Fact]
    public async Task A_profile_the_server_marked_invalid_is_said_before_any_wipe()
    {
        var (server, launch, started, _) = Setup();
        server.Invalid = true;

        Assert.Equal(DirectLaunchProblem.ProfileInvalid, (await launch.RunAsync(Trap, new DirectLaunchOptions { Wipe = true }, null, default)).Problem);
        Assert.DoesNotContain(server.Calls, c => c.Path == SptLauncherApi.WipePath);
        Assert.Empty(started);
    }

    [Fact]
    public async Task Clear_cache_removes_sptappdata()
    {
        var (_, launch, _, _) = Setup();
        Write(Path.Combine(_server, "user", "sptappdata", "cache.bin"), "x");

        await launch.RunAsync(Trap, new DirectLaunchOptions { ClearCache = true }, null, default);

        Assert.False(Directory.Exists(Path.Combine(_server, "user", "sptappdata")));
    }

    [Fact]
    public async Task Bundles_the_mods_already_have_are_not_downloaded_and_the_rest_go_to_the_cache()
    {
        var (server, launch, _, _) = Setup();
        var have = Encoding.UTF8.GetBytes("bundle one");
        Write(Path.Combine(_server, "user", "mods", "Weapons", "bundles", "assets", "one.bundle"), "bundle one");
        var mtime = File.GetLastWriteTimeUtc(Path.Combine(_server, "user", "mods", "Weapons", "bundles", "assets", "one.bundle")).Ticks;
        var two = Encoding.UTF8.GetBytes("bundle two!");
        server.Bundles =
        [
            new SptBundleEntry { FileName = "assets/one.bundle", ModPath = "user/mods/Weapons", Size = have.Length, Crc = Crc32.Of(have), ModifiedUtcTicks = mtime },
            new SptBundleEntry { FileName = "assets/two.bundle", ModPath = "user/mods/Weapons", Size = two.Length, Crc = Crc32.Of(two) },
        ];
        server.BundleFiles["assets/two.bundle"] = two;
        var stages = new List<DirectLaunchProgress>();

        var result = await launch.RunAsync(Trap, new DirectLaunchOptions(), new SyncProgress<DirectLaunchProgress>(stages.Add), default);

        Assert.True(result.Started);
        Assert.DoesNotContain(server.Calls, c => c.Path.EndsWith("one.bundle"));
        var cached = Path.Combine(_server, "user", "cache", "bundles", Crc32.Of(two).ToString("X8"), "assets", "two.bundle");
        Assert.Equal("bundle two!", File.ReadAllText(cached));
        Assert.Contains(stages, s => s.Stage == DirectLaunchStage.Bundles);
        Assert.Equal(DirectLaunchStage.Starting, stages[^1].Stage);
    }

    [Fact]
    public async Task A_bundle_that_will_not_download_stops_the_start()
    {
        var (server, launch, started, _) = Setup();
        server.Bundles = [new SptBundleEntry { FileName = "gone.bundle", ModPath = "user/mods/X", Size = 5, Crc = 1 }];

        var result = await launch.RunAsync(Trap, new DirectLaunchOptions(), null, default);

        Assert.Equal(DirectLaunchProblem.BundlesFailed, result.Problem);
        Assert.Equal("1|gone.bundle", result.Detail);
        Assert.Empty(started);
    }

    [Fact]
    public async Task The_game_is_started_from_its_folder_with_the_profiles_token()
    {
        var (_, launch, started, _) = Setup();

        await launch.RunAsync(Trap, new DirectLaunchOptions(), null, default);

        var start = Assert.Single(started);
        Assert.Equal(Game("EscapeFromTarkov.exe"), start.FileName);
        Assert.Equal(_game, start.WorkingDirectory);
        Assert.False(start.UseShellExecute);
        Assert.Contains("-token=6abee519842869498c34024b", start.Arguments);
    }

    [Fact]
    public void Crc32_is_the_standard_one() =>
        Assert.Equal(0xCBF43926u, Crc32.Of(Encoding.ASCII.GetBytes("123456789")));

    // ---- profiles and the launcher's settings, from disk ---------------------------------------

    [Fact]
    public void Profiles_are_read_from_their_files_before_the_server_is_up()
    {
        Write(Path.Combine(_server, "user", "profiles", "6abee519842869498c34024b.json"), """
            { "info": { "id": "6abee519842869498c34024b", "username": "trap", "edition": "SPT Developer", "wipe": false, "aid": 1 },
              "characters": { "pmc": { "Info": { "Nickname": "Trap", "Level": 64, "Side": "Usec" } } } }
            """);
        Write(Path.Combine(_server, "user", "profiles", "notes.json"), """{ "something": "else" }""");

        var profile = Assert.Single(SptLocalProfiles.Read(_game));

        Assert.Equal(("trap", "Trap", 64, "Usec", "6abee519842869498c34024b", "SPT Developer"),
            (profile.Username, profile.Nickname, profile.Level, profile.Side, profile.ProfileId, profile.Edition));
    }

    [Fact]
    public void The_launchers_own_settings_are_read()
    {
        Write(Path.Combine(_server, "user", "Launcher", "LauncherSettings.json"), """
            { "ClearCacheOnLaunch": true, "ExcludeFromCleanup": ["BattlEye"],
              "PreferredProfile": { "ServerId": "1721162719", "ProfileId": "6abee519842869498c34024b" } }
            """);

        var settings = SptLauncherSettings.Read(_server);

        Assert.True(settings.ClearCacheOnLaunch);
        Assert.Equal(["BattlEye"], settings.ExcludeFromCleanup);
        Assert.Equal("6abee519842869498c34024b", settings.PreferredProfileId);
    }

    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value)
        {
            lock (this) report(value);
        }
    }

    [Theory]
    [InlineData("game/a/b.dll", true)]
    [InlineData("game/../outside.dll", false)]
    [InlineData("elsewhere/x.dll", false)]
    [InlineData("game/bad\0name", false)]
    public void PathsToWrite_MustLieInTheirFolder_AndUnresolvableOnesDont(string relative, bool inside)
    {
        var root = Path.Combine(Path.GetTempPath(), "ssptmm-inside");
        var path = Path.Combine(root, relative);
        Assert.Equal(inside, SptDirectLaunch.IsSafelyInside(path, Path.Combine(root, "game")));
    }
}
