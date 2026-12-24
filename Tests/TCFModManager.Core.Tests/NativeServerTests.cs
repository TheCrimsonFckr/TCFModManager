using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

public class NativeServerTests : IDisposable
{
    private const string Ours = "/home/me/Games/SPT/SPT_Runtime/SPT.Server.Linux";

    private readonly string _proc = Path.Combine(Path.GetTempPath(), $"proc-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_proc)) Directory.Delete(_proc, true);
    }

    private void Process(string pid, string comm, string cmdline)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_proc, pid)).FullName;
        File.WriteAllText(Path.Combine(folder, "comm"), comm + "\n");
        File.WriteAllText(Path.Combine(folder, "cmdline"), cmdline);
    }

    [Fact]
    public void Finds_only_the_server_itself()
    {
        Process("100", "SPT.Server.Linu", Ours + "\0");
        Process("101", "SPT.Server.Linu", "./SPT.Server.Linux\0--flag\0");
        Process("102", "konsole", "konsole\0-e\0" + Ours + "\0");
        Process("103", "SPT.Server.Linu", "");
        Process("self", "SPT.Server.Linu", Ours + "\0");
        Directory.CreateDirectory(Path.Combine(_proc, "104"));

        Assert.Equal(["./SPT.Server.Linux", Ours], NativeServer.Read(_proc).Order());
    }

    [Fact]
    public void No_proc_folder_finds_nothing() => Assert.Empty(NativeServer.Read(_proc));

    [Theory]
    [InlineData(Ours, true)]
    [InlineData("/home/me/link/SPT.Server.Linux", true)]
    [InlineData("./SPT.Server.Linux", true)]
    [InlineData("/home/me/Games/Other/SPT_Runtime/SPT.Server.Linux", false)]
    [InlineData("/app/SPT.Server.Linux", false)]
    public void Counts_a_server_as_this_installs_unless_it_is_elsewhere(string started, bool expected) =>
        Assert.Equal(expected, NativeServer.MayBe(started, Ours, p => p.Contains("/link/") ? Ours : null));

    [Fact]
    public void A_server_counts_when_the_install_has_no_linux_path() =>
        Assert.True(NativeServer.MayBe("/app/SPT.Server.Linux", null, _ => null));

    [Theory]
    [InlineData("SPT.Server.Linux", true)]
    [InlineData("SPT.Server.exe", false)]
    [InlineData("EscapeFromTarkov.exe", false)]
    public void Is_told_from_the_other_blockers(string name, bool expected) => Assert.Equal(expected, NativeServer.Is(name));

    [Fact]
    public void Outside_wine_there_is_none() => Assert.False(NativeServer.IsRunning(null));
}
