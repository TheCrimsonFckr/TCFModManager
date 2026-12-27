using TCFModManager.Core.ServerMap.Hosting;
using Xunit;

namespace TCFModManager.Core.Tests.Hosting;

[Collection("Server map host")]
public class HostKeyTests
{
    private const string Alphabet = "23456789ABCDEFGHJKMNPQRSTVWXYZ";

    [Fact]
    public void A_generated_key_is_six_groups_of_four_from_the_unambiguous_alphabet()
    {
        using var dir = new TempDirectory();
        var key = HostKey.Current(dir.Path);

        var groups = key.Split('-');
        Assert.Equal(6, groups.Length);
        Assert.All(groups, g => Assert.Equal(4, g.Length));
        Assert.All(key.Replace("-", ""), c => Assert.Contains(c, Alphabet));
    }

    [Theory]
    [InlineData("ABCD-EFGH-JKMN", "abcd efgh jkmn")]
    [InlineData("ABCD-EFGH-JKMN", "ABCDEFGHJKMN")]
    [InlineData("ABCD-EFGH-JKMN", "  abcd-efgh-jkmn\r\n")]
    public void Verify_ignores_case_dashes_and_spacing(string expected, string presented) =>
        Assert.True(HostKey.Verify(expected, presented));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ABCD-EFGH-JKMP")]
    [InlineData("ABCD-EFGH")]
    public void Verify_refuses_anything_else(string? presented) =>
        Assert.False(HostKey.Verify("ABCD-EFGH-JKMN", presented));

    [Fact]
    public void The_first_read_writes_the_key_file()
    {
        using var dir = new TempDirectory();

        var key = HostKey.Current(dir.Path);

        Assert.Equal(key, File.ReadAllText(dir.File(HostKey.FileName)).Trim());
    }

    [Fact]
    public void A_hand_edited_key_file_is_the_key()
    {
        using var dir = new TempDirectory();
        HostKey.Current(dir.Path);

        File.WriteAllText(dir.File(HostKey.FileName), "MY-OWN-KEY-1234\n");
        File.SetLastWriteTimeUtc(dir.File(HostKey.FileName), DateTime.UtcNow.AddMinutes(1));

        Assert.Equal("MY-OWN-KEY-1234", HostKey.Current(dir.Path));
    }

    [Fact]
    public void A_key_that_vanished_under_a_running_server_is_kept_not_reminted()
    {
        using var dir = new TempDirectory();
        var key = HostKey.Current(dir.Path);

        File.Delete(dir.File(HostKey.FileName));

        Assert.Equal(key, HostKey.Current(dir.Path));
    }

    [Fact]
    public void A_second_config_folder_gets_its_own_key_file()
    {
        using var first = new TempDirectory();
        using var second = new TempDirectory();

        var a = HostKey.Current(first.Path);
        var b = HostKey.Current(second.Path);

        Assert.NotEqual(a, b);
        Assert.True(File.Exists(second.File(HostKey.FileName)));
    }

    // ---- a key file that can't be read (OPEN-103 S19) ----

    // Open and unshared on Windows; without read permission elsewhere.
    private sealed class Unreadable : IDisposable
    {
        private readonly FileStream? _open;
        private readonly string _file;

        public Unreadable(string file)
        {
            _file = file;
            if (OperatingSystem.IsWindows()) _open = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            else File.SetUnixFileMode(file, UnixFileMode.UserWrite);
        }

        public void Dispose()
        {
            _open?.Dispose();
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(_file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    [Fact]
    public void A_key_file_that_cannot_be_read_is_not_replaced()
    {
        using var dir = new TempDirectory();
        var file = dir.File(HostKey.FileName);
        File.WriteAllText(file, "HAND-EDOU-TKEY");

        using (new Unreadable(file)) Assert.Equal("", HostKey.Current(dir.Path));

        Assert.Equal("HAND-EDOU-TKEY", File.ReadAllText(file));
        Assert.Equal("HAND-EDOU-TKEY", HostKey.Current(dir.Path));
    }

    [Fact]
    public void Another_folders_key_is_not_used_for_one_that_cannot_be_read()
    {
        using var first = new TempDirectory();
        using var second = new TempDirectory();
        HostKey.Current(first.Path);
        File.WriteAllText(second.File(HostKey.FileName), "HAND-EDOU-TKEY");

        using (new Unreadable(second.File(HostKey.FileName))) Assert.Equal("", HostKey.Current(second.Path));
    }

    [Fact]
    public void An_empty_key_file_still_gets_a_new_key()
    {
        using var dir = new TempDirectory();
        File.WriteAllText(dir.File(HostKey.FileName), "  \n");

        var key = HostKey.Current(dir.Path);

        Assert.Equal(29, key.Length);
        Assert.Equal(key, File.ReadAllText(dir.File(HostKey.FileName)).Trim());
    }

    [Theory]
    [InlineData("")]
    [InlineData("---")]
    [InlineData("AAAA")]
    public void With_no_key_nothing_is_accepted(string presented) => Assert.False(HostKey.Verify("", presented));

    [Fact]
    public void While_the_key_cannot_be_read_only_hello_is_answered()
    {
        using var dir = new TempDirectory();
        File.WriteAllText(dir.File(HostKey.FileName), "HAND-EDOU-TKEY");

        using (new Unreadable(dir.File(HostKey.FileName)))
        {
            using var host = new ServerMapHost(dir.Path, dir.Path);
            int Status(string route) => host.Handle(new HostRequest("GET", ServerMapHost.RoutePrefix + route, "",
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [HostKey.HeaderName] = "---" }, [], System.Net.IPAddress.Loopback)).StatusCode;

            Assert.Equal((200, 401), (Status("/hello"), Status("/list")));
        }
    }
}
