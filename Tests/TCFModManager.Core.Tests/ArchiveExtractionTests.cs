using System.Security.Cryptography;
using Xunit;
using TCFModManager.Core.Services;

namespace TCFModManager.Core.Tests;

//
// D24 (CLOSED-10): every archive format a Forge download can be extracts the same tree. Before
// v1.19.0 SharpCompress's forward-only reader threw for non-solid archives other than 7z (tar, a
// non-solid RAR), so those installs failed.
//
// The fixtures were built with 7-Zip, RAR 5 and GNU tar from one tree of six files; each archive must
// give back those six files byte-for-byte.
//
public sealed class ArchiveExtractionTests : IDisposable
{
    private static readonly Dictionary<string, string> Expected = new(StringComparer.Ordinal)
    {
        ["BepInEx/plugins/ArchiveTest/ArchiveTest.dll"] = "cc85e75b5c0693ca380345da13ad9a6e48ba0a014ae4ca2965974b4e853cd300",
        ["BepInEx/plugins/ArchiveTest/file1.txt"] = "f88136787f1ac2f3b929c76674f8faaf5ca0da35308a846af3a86cb516c02b0e",
        ["BepInEx/plugins/ArchiveTest/file2.txt"] = "ede1b06a840095b7491d41641351767257ae7fc6f5dc57bbc565cc05ef895ce4",
        ["BepInEx/plugins/ArchiveTest/file3.txt"] = "9ede336668c893edafb4db42bac3e3b5fd13c8cb180cf0ae3bda8def8e7ea6bb",
        ["SPT/user/mods/ArchiveTest/config/config.json"] = "6b22a6d8e5746c0e3235bcbafa5a3a84d3755953ba960f65020281b9d4a51e14",
        ["SPT/user/mods/ArchiveTest/package.json"] = "318b863696005d558b53daf10e0e86cddb175de8d74d146fc18dc5b45086e2fe",
    };

    // <temp>\<guid>\extract is extracted into; <temp>\<guid>\target is where link.tar's link points.
    private readonly string _base = Path.Combine(Path.GetTempPath(), "tcfmm-extract-" + Guid.NewGuid().ToString("N"));
    private string _root => Path.Combine(_base, "extract");
    private string _target => Path.Combine(_base, "target");

    public void Dispose()
    {
        try { Directory.Delete(_base, recursive: true); } catch (IOException) { }
    }

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Archives", name);

    [Theory]
    [InlineData("solid.7z")]
    [InlineData("nonsolid.7z")]
    [InlineData("solid.rar")]
    [InlineData("nonsolid.rar")]
    [InlineData("mod.tar")]
    [InlineData("mod.tar.gz")]
    public async Task Every_format_extracts_the_same_tree(string fixture)
    {
        await ModInstallService.ExtractArchiveAsync(Fixture(fixture), _root, status: null, CancellationToken.None);

        var actual = Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)
            .ToDictionary(
                f => Path.GetRelativePath(_root, f).Replace('\\', '/'),
                f => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(f))),
                StringComparer.Ordinal);

        Assert.Equal(Expected.OrderBy(p => p.Key), actual.OrderBy(p => p.Key));
    }

    // ---- OPEN-103 S19: an archive that unpacks to far more than it should ----

    private string Zip(params (string Name, int Length)[] files)
    {
        Directory.CreateDirectory(_base);
        var path = Path.Combine(_base, "bomb.zip");
        using var archive = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create);
        foreach (var (name, length) in files)
        {
            using var entry = archive.CreateEntry(name).Open();
            entry.Write(new byte[length]);
        }

        return path;
    }

    private long Written() =>
        Directory.Exists(_root) ? Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length) : 0;

    private async Task<ModInstallException> Refused(string archive, long max)
    {
        var ex = await Assert.ThrowsAsync<ModInstallException>(() =>
            ModInstallService.ExtractArchiveAsync(archive, _root, status: null, CancellationToken.None, maxBytes: max));
        Assert.Equal(ModInstallFailure.UnpacksTooLarge, ex.Reason);
        Assert.Equal(max, ex.ExpectedBytes);
        return ex;
    }

    [Theory]
    [InlineData("solid.7z")]
    [InlineData("nonsolid.7z")]
    [InlineData("solid.rar")]
    [InlineData("nonsolid.rar")]
    [InlineData("mod.tar")]
    [InlineData("mod.tar.gz")]
    public async Task Every_format_stops_at_the_limit(string fixture)
    {
        await Refused(Fixture(fixture), 3 * UnpackBudget.PerFile);
        Assert.True(Written() <= 3 * UnpackBudget.PerFile);
    }

    [Fact]
    public async Task A_zip_stops_part_way_through_the_file_that_goes_over()
    {
        await Refused(Zip(("BepInEx/plugins/A/a.dll", 1000), ("BepInEx/plugins/A/big.bin", 50_000_000)), 1_000_000);
        Assert.InRange(Written(), 1, 1_000_000);
    }

    [Fact]
    public async Task A_zip_that_says_a_file_is_small_is_still_stopped()
    {
        var path = Zip(("BepInEx/plugins/A/big.bin", 50_000_000));
        var bytes = File.ReadAllBytes(path);
        var size = BitConverter.GetBytes(50_000_000);
        for (var i = 0; i + 4 <= bytes.Length; i++)
            if (bytes.AsSpan(i, 4).SequenceEqual(size)) BitConverter.GetBytes(10).CopyTo(bytes, i);
        File.WriteAllBytes(path, bytes);

        await Record.ExceptionAsync(() =>
            ModInstallService.ExtractArchiveAsync(path, _root, status: null, CancellationToken.None, maxBytes: 1_000_000));
        Assert.InRange(Written(), 0, 1_000_000);
    }

    [Fact]
    public async Task An_archive_of_countless_empty_files_is_stopped()
    {
        var files = Enumerable.Range(0, 500).Select(i => ($"BepInEx/plugins/A/{i}.txt", 0)).ToArray();

        await Refused(Zip(files), 100 * UnpackBudget.PerFile);
        Assert.InRange(Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories).Count(), 1, 100);
    }

    [Fact]
    public async Task Under_the_limit_everything_comes_out()
    {
        await ModInstallService.ExtractArchiveAsync(Zip(("BepInEx/plugins/A/a.dll", 50_000_000)), _root, null, CancellationToken.None, maxBytes: 60_000_000);

        Assert.Equal(50_000_000, Written());
    }

    [Theory]
    [InlineData(0, UnpackBudget.Least)]
    [InlineData(20L * 1024 * 1024, UnpackBudget.Least)]
    [InlineData(500L * 1024 * 1024, 50_000L * 1024 * 1024)]
    [InlineData(long.MaxValue, long.MaxValue)]
    public void The_limit_grows_with_the_archive(long archive, long expected) => Assert.Equal(expected, UnpackBudget.For(archive));

    [Theory]
    [InlineData("solid.7z")]
    [InlineData("nonsolid.7z")]
    [InlineData("solid.rar")]
    [InlineData("nonsolid.rar")]
    [InlineData("mod.tar")]
    public async Task UnpackedSize_is_every_file_unpacked(string fixture)
    {
        await ModInstallService.ExtractArchiveAsync(Fixture(fixture), _root, status: null, CancellationToken.None);
        var expected = Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);

        Assert.Equal(expected, ArchiveLayout.UnpackedSize(Fixture(fixture)));
    }

    [Fact]
    public void UnpackedSize_of_a_zip_is_its_entries_unpacked()
    {
        Directory.CreateDirectory(_base);
        var zip = Path.Combine(_base, "mod.zip");
        using (var archive = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
        {
            foreach (var (name, length) in new[] { ("BepInEx/plugins/A/A.dll", 5000), ("SPT/user/mods/A/package.json", 300) })
            {
                using var stream = archive.CreateEntry(name).Open();
                stream.Write(new byte[length]);
            }
        }

        Assert.Equal(5300, ArchiveLayout.UnpackedSize(zip));
    }

    [Fact]
    public void UnpackedSize_of_something_that_is_not_an_archive_is_null()
    {
        Directory.CreateDirectory(_base);
        var junk = Path.Combine(_base, "junk.bin");
        File.WriteAllBytes(junk, [1, 2, 3, 4, 5, 6, 7, 8]);

        Assert.Null(ArchiveLayout.UnpackedSize(junk));
    }

    // ../escape.txt - on the random-access path (tar) and the stream path (tar.gz) alike.
    [Theory]
    [InlineData("escape.tar")]
    [InlineData("escape.tar.gz")]
    public async Task An_entry_climbing_out_is_refused_and_nothing_lands_outside(string fixture)
    {
        var ex = await Assert.ThrowsAsync<ModInstallException>(() =>
            ModInstallService.ExtractArchiveAsync(Fixture(fixture), _root, status: null, CancellationToken.None));

        Assert.Equal(ModInstallFailure.UnsafeArchiveEntry, ex.Reason);
        Assert.False(File.Exists(Path.Combine(_base, "escape.txt")));
    }

    //
    // A tar holding a link (X/out -> ../../../../target) and then a file under it (X/out/pwned.txt).
    // Writing that file must never follow the link out of the extraction folder.
    //
    [Fact]
    public async Task A_link_in_an_archive_is_never_written_through()
    {
        Directory.CreateDirectory(_target);

        try
        {
            await ModInstallService.ExtractArchiveAsync(Fixture("link.tar"), _root, status: null, CancellationToken.None);

            // SharpCompress doesn't create links at all - and if a later version did, the install
            // refuses the tree (ArchiveContainsLink) before placing anything.
            Assert.Null(InstallPathGuard.FirstLink(_root));
        }
        catch (ModInstallException)
        {
            // Refusing the archive outright is fine too.
        }

        Assert.Empty(Directory.EnumerateFileSystemEntries(_target));
    }
}
