using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

public class LinuxShortcutTests
{
    private static readonly LinuxShortcutTexts Texts = new("Play", "Plays", "It's open", "Stopped", "No umu", "Press Enter");

    private static Func<string, string?> Env(params (string Name, string Value)[] set) =>
        name => set.Where(s => s.Name == name).Select(s => s.Value).FirstOrDefault();

    [Fact]
    public void Umu_is_read_from_what_it_sets()
    {
        var runner = LinuxShortcut.FindRunner(
            Env(("STEAM_COMPAT_DATA_PATH", "/home/me/pfx"), ("WINEPREFIX", "/home/me/pfx/pfx/"), ("PROTONPATH", "/home/me/GE"), ("UMU_ID", "umu-default"), ("GAMEID", "umu-default")),
            () => null);

        Assert.Equal(new LinuxRunner(true, "/home/me/GE", "/home/me/pfx"), runner);
    }

    [Fact]
    public void A_game_id_of_its_own_is_kept() =>
        Assert.Equal("umu-tarkov", LinuxShortcut.FindRunner(
            Env(("STEAM_COMPAT_DATA_PATH", "/p"), ("PROTONPATH", "/GE"), ("UMU_ID", "umu-tarkov"), ("GAMEID", "umu-tarkov")), () => null)?.GameId);

    [Fact]
    public void Proton_without_umu_is_not_guessed_at() =>
        Assert.Null(LinuxShortcut.FindRunner(Env(("STEAM_COMPAT_DATA_PATH", "/p"), ("WINEPREFIX", "/p/pfx")), () => "/usr/bin/wine"));

    [Fact]
    public void Wine_needs_its_prefix_and_itself()
    {
        Assert.Equal(new LinuxRunner(false, "/usr/bin/wine", "/home/me/.wine"), LinuxShortcut.FindRunner(Env(("WINEPREFIX", "/home/me/.wine")), () => "/usr/bin/wine"));
        Assert.Null(LinuxShortcut.FindRunner(Env(("WINEPREFIX", "/home/me/.wine")), () => null));
        Assert.Null(LinuxShortcut.FindRunner(Env(), () => "/usr/bin/wine"));
    }

    [Theory]
    [InlineData(@"\??\X:\", @"X:\")]
    [InlineData(@"\??\Z:\home\me", @"Z:\home\me")]
    [InlineData("/home/me", null)]
    [InlineData(@"\??\unix\home\me", null)]
    [InlineData(null, null)]
    public void Reads_wines_own_way_of_writing_a_path(string? path, string? expected) =>
        Assert.Equal(expected, LinuxShortcut.FromNtPath(path));

    [Theory]
    [InlineData("/home/me/Games/SPT", "'/home/me/Games/SPT'")]
    [InlineData("/home/me/it's $(rm) \"x\"", "'/home/me/it'\\''s $(rm) \"x\"'")]
    public void A_path_stays_one_word_in_the_script(string path, string expected) => Assert.Equal(expected, LinuxShortcut.Quote(path));

    [Theory]
    [InlineData("/home/me/My Games/q.sh", "\"/home/me/My Games/q.sh\"")]
    [InlineData("/a$b/100%/q.sh", "\"/a\\\\$b/100%%/q.sh\"")]
    public void A_path_stays_one_argument_in_the_entry(string path, string expected) => Assert.Equal(expected, LinuxShortcut.ExecArgument(path));

    [Theory]
    [InlineData("# comment\nXDG_DESKTOP_DIR=\"$HOME/Schreibtisch\"\n", "Schreibtisch")]
    [InlineData("XDG_DESKTOP_DIR=\"/data/desk/\"", "/data/desk")]
    [InlineData("XDG_DESKTOP_DIR=\"$HOME/\"", "")]
    [InlineData("XDG_MUSIC_DIR=\"$HOME/Music\"", null)]
    public void Finds_the_desktop_folder(string userDirs, string? expected) => Assert.Equal(expected, LinuxShortcut.ReadDesktop(userDirs));

    [Fact]
    public void The_script_opens_the_app_the_way_it_runs_now()
    {
        var umu = LinuxShortcut.Script("/s/SPT.Server.Linux", [6970, 6969], "/s/TCFModManager.exe", "--quick-play", new LinuxRunner(true, "/GE", "/p"), Texts);
        var wine = LinuxShortcut.Script("/s/SPT.Server.Linux", [6969], "/s/TCFModManager.exe", "--quick-play", new LinuxRunner(false, "/usr/bin/wine", "/p"), Texts);

        Assert.Contains("for port in 6969 6970; do", umu);
        Assert.Contains("export PROTONPATH='/GE'", umu);
        Assert.Contains("umu-run \"$app\" --quick-play", umu);
        Assert.Contains("fail 'It'\\''s open'", umu);
        Assert.DoesNotContain("umu", wine);
        Assert.Contains("\"$wine\" \"$app\" --quick-play", wine);
        Assert.DoesNotContain("\r", umu + wine);
    }

    [Fact]
    public void Without_the_linux_server_there_is_no_shortcut() =>
        Assert.Equal(LinuxShortcutProblem.NoLinuxServer, LinuxShortcut.Create(null, "app.exe", "", Texts, _ => { }).Problem);
}
