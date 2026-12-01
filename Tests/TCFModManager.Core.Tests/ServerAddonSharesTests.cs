using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

public sealed class ServerAddonSharesTests : IDisposable
{
    private const string Folder = "DefinitiveWeaponVariants";
    private const int ParentId = 2010;
    private const int BackportId = 28;
    private const int PictureId = 61;

    private readonly string _installRoot = Path.Combine(Path.GetTempPath(), "TCFModManagerTests_" + Guid.NewGuid());
    private string Mods => Path.Combine(_installRoot, "SPT_Runtime", "user", "mods");
    private string ModsOff => Mods + ".disabled";

    public void Dispose()
    {
        if (Directory.Exists(_installRoot)) Directory.Delete(_installRoot, recursive: true);
    }

    [Fact]
    public void AddonInItsParentsServerFolder_GetsAnEntryOfItsOwn()
    {
        WriteParent(Mods);
        Write(Mods, Folder, "db/01_Variants/20_BackportVariants.json");

        var mods = Scan(ParentRecord(), BackportRecord());

        Assert.Equal(2, mods.Count);

        var parent = Assert.Single(mods, m => !m.ShareOwnerIsAddon);
        Assert.Equal(Folder, parent.Name);
        Assert.Equal(ParentId, parent.ShareOwnerModId);
        Assert.Equal(["db/01_Variants/000_UniqueVariants.json", "package.json"], parent.OwnedFiles);

        var addon = Assert.Single(mods, m => m.ShareOwnerIsAddon);
        Assert.Equal("wtt-content-backport-variant-weapons", addon.Name);
        Assert.Equal(BackportId, addon.ShareOwnerModId);
        Assert.Equal(InstalledModTarget.Server, addon.Target);
        Assert.Equal(["db/01_Variants/20_BackportVariants.json"], addon.OwnedFiles);
        Assert.Equal(Path.Combine(Mods, Folder), addon.FolderPath);
    }

    [Fact]
    public void AddonDisabledOnItsOwn_TheDisabledSideIsTheAddonAlone_AndTheParentStaysAShare()
    {
        WriteParent(Mods);
        Write(ModsOff, Folder, "db/01_Variants/20_BackportVariants.json");

        var mods = Scan(ParentRecord(), BackportRecord());

        Assert.Equal(2, mods.Count);

        var parent = Assert.Single(mods, m => !m.ShareOwnerIsAddon);
        Assert.False(parent.IsDisabled);
        Assert.NotNull(parent.OwnedFiles);

        var addon = Assert.Single(mods, m => m.ShareOwnerIsAddon);
        Assert.True(addon.IsDisabled);
        Assert.Equal(Path.Combine(ModsOff, Folder), addon.FolderPath);
    }

    [Fact]
    public void AddonWithAServerFolderOfItsOwn_IsLeftAsAPlainFolder()
    {
        Write(Mods, "DWVCoreSlotPicture", "config.json");
        Write(Mods, "DWVCoreSlotPicture", "db/10_Slots/mod_core.png");

        var picture = Record(PictureId, true, "Variant Core Slot Picture",
            "SPT_Runtime/user/mods/DWVCoreSlotPicture/config.json",
            "SPT_Runtime/user/mods/DWVCoreSlotPicture/db/10_Slots/mod_core.png");

        var mod = Assert.Single(Scan(picture));
        Assert.Equal("DWVCoreSlotPicture", mod.Name);
        Assert.Null(mod.OwnedFiles);
        Assert.Null(mod.ShareOwnerModId);
    }

    [Fact]
    public void ServerFolderNoAddonPlacedInto_IsLeftAsAPlainFolder()
    {
        WriteParent(Mods);

        var mod = Assert.Single(Scan(ParentRecord()));
        Assert.Null(mod.OwnedFiles);
    }

    private List<InstalledMod> Scan(params InstalledModRecord[] records) =>
        InstalledModScanner.Scan(_installRoot, new ModOwnership(records));

    private static void Write(string container, string folder, string relative)
    {
        var path = Path.Combine(container, folder, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{}");
    }

    private static void WriteParent(string container)
    {
        Directory.CreateDirectory(Path.Combine(container, Folder));
        File.WriteAllText(Path.Combine(container, Folder, "package.json"), """{ "name": "DefinitiveWeaponVariants", "version": "5.0.1" }""");
        Write(container, Folder, "db/01_Variants/000_UniqueVariants.json");
    }

    private InstalledModRecord ParentRecord() =>
        Record(ParentId, false, "Definitive Weapon Variants",
            $"SPT_Runtime/user/mods/{Folder}/package.json",
            $"SPT_Runtime/user/mods/{Folder}/db/01_Variants/000_UniqueVariants.json");

    private InstalledModRecord BackportRecord()
    {
        var record = Record(BackportId, true, "WTT-Content Backport Variant Weapons",
            $"SPT_Runtime/user/mods/{Folder}/db/01_Variants/20_BackportVariants.json");
        record.Slug = "wtt-content-backport-variant-weapons";
        return record;
    }

    private InstalledModRecord Record(int id, bool isAddon, string name, params string[] files) =>
        new()
        {
            ModId = id,
            IsAddon = isAddon,
            Name = name,
            Version = "1.0.0",
            InstalledAt = new DateTimeOffset(2026, 11, 27, 17, 0, 0, TimeSpan.Zero),
            Files = [.. files],
            InstallPath = InstallStamp.Of(_installRoot),
        };
}
