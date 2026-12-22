using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

public class ClientLoadCheckTests
{
    [Fact]
    public void ATypeWithItsAssembly_SplitsAtTheFirstComma() =>
        Assert.Equal(("EFT.Player", "Assembly-CSharp"),
            ClientLoadCheck.SplitTypeName("EFT.Player, Assembly-CSharp, Version=0.0.0.0, Culture=neutral, PublicKeyToken=null"));

    [Fact]
    public void ANestedType_KeepsThePlus() =>
        Assert.Equal(("EFT.Player+FirearmController", "Assembly-CSharp"),
            ClientLoadCheck.SplitTypeName("EFT.Player+FirearmController, Assembly-CSharp"));

    [Fact]
    public void ATypeWithNoAssembly_HasNone() =>
        Assert.Equal(("EFT.Player", null), ClientLoadCheck.SplitTypeName("EFT.Player"));

    [Fact]
    public void AGenericInstance_ComesBackAsItsGenericType_WithTheOuterAssembly() =>
        Assert.Equal(("System.Collections.Generic.List`1", "mscorlib"),
            ClientLoadCheck.SplitTypeName("System.Collections.Generic.List`1[[EFT.Player, Assembly-CSharp, Version=0.0.0.0]], mscorlib, Version=4.0.0.0"));

    [Fact]
    public void AGenericInstanceWithTwoArguments_SplitsOutsideTheBrackets() =>
        Assert.Equal(("System.Collections.Generic.Dictionary`2", "mscorlib"),
            ClientLoadCheck.SplitTypeName("System.Collections.Generic.Dictionary`2[[System.String, mscorlib],[EFT.Player, Assembly-CSharp]], mscorlib"));

    [Fact]
    public void SpacesAroundTheParts_AreTrimmed() =>
        Assert.Equal(("EFT.Player", "Assembly-CSharp"), ClientLoadCheck.SplitTypeName("  EFT.Player ,  Assembly-CSharp "));
}

// The check over whole installs: SPT 4.1's (Mono, BepInEx 5) and SPT 5.0's (IL2CPP, BepInEx 6).
public sealed class ClientLoadCheckInstallTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "tcfmm-clients-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private void Dll(string folder, string name, string[]? defines = null, (string Assembly, string Type)[]? uses = null)
    {
        var md = new MetadataBuilder();
        md.AddModule(0, md.GetOrAddString(name + ".dll"), md.GetOrAddGuid(Guid.NewGuid()), default, default);
        md.AddAssembly(md.GetOrAddString(name), new Version(1, 0, 0, 0), default, default, default, AssemblyHashAlgorithm.None);
        md.AddTypeDefinition(default, default, md.GetOrAddString("<Module>"), default, MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));

        foreach (var type in defines ?? [])
            md.AddTypeDefinition(TypeAttributes.Public, md.GetOrAddString("EFT"), md.GetOrAddString(type), default, MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));

        foreach (var from in (uses ?? []).GroupBy(u => u.Assembly))
        {
            var assembly = md.AddAssemblyReference(md.GetOrAddString(from.Key), new Version(1, 0, 0, 0), default, default, default, default);
            foreach (var use in from) md.AddTypeReference(assembly, md.GetOrAddString("EFT"), md.GetOrAddString(use.Type));
        }

        var image = new BlobBuilder();
        new ManagedPEBuilder(PEHeaderBuilder.CreateLibraryHeader(), new MetadataRootBuilder(md), new BlobBuilder()).Serialize(image);

        var path = Path.Combine(_root, folder.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(path);
        File.WriteAllBytes(Path.Combine(path, name + ".dll"), image.ToArray());
    }

    private void Spt50(bool started = true)
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "GameAssembly.dll"), "the game");
        Dll("BepInEx/core", "BepInEx.Core", ["BasePlugin"]);
        Dll("dotnet", "System.Runtime", ["Object"]);
        Dll("EscapeFromTarkov_Data/Managed", "Assembly-CSharp", ["OldPlayer"]);
        if (started) Dll("BepInEx/interop", "Assembly-CSharp", ["Player"]);
    }

    private void Spt41()
    {
        Dll("BepInEx/core", "BepInEx", ["BaseUnityPlugin"]);
        Dll("EscapeFromTarkov_Data/Managed", "Assembly-CSharp", ["Player"]);
    }

    [Fact]
    public void On5_0_APluginIsCheckedAgainstTheInteropAssembliesAndDotnet()
    {
        Spt50();
        Dll("BepInEx/plugins", "Good", uses: [("BepInEx.Core", "BasePlugin"), ("System.Runtime", "Object"), ("Assembly-CSharp", "Player")]);

        Assert.True(ClientLoadCheck.CanRun(_root));
        Assert.Empty(ClientLoadCheck.Run(_root));
    }

    [Fact]
    public void On5_0_AnOlderGamesManagedFolder_IsNotRead()
    {
        Spt50();
        Dll("BepInEx/plugins", "Stale", uses: [("Assembly-CSharp", "OldPlayer")]);

        var finding = Assert.Single(ClientLoadCheck.Run(_root));
        Assert.Equal((ClientLoadProblem.MissingType, "Assembly-CSharp", "EFT.OldPlayer"), (finding.Problem, finding.Assembly, finding.Type));
    }

    [Fact]
    public void On5_0_BeforeTheFirstGameStart_ItCannotRun()
    {
        Spt50(started: false);
        Assert.False(ClientLoadCheck.CanRun(_root));
    }

    [Fact]
    public void On5_0_AModForBepInEx5_IsSaidOnce()
    {
        Spt50();
        Dll("BepInEx/plugins", "Old", uses: [("BepInEx", "BaseUnityPlugin"), ("Assembly-CSharp", "Gone"), ("UnityEngine", "Object")]);

        Assert.Equal(ClientLoadProblem.ForBepInEx5, Assert.Single(ClientLoadCheck.Run(_root)).Problem);
    }

    [Fact]
    public void On4_1_TheManagedFolderIsRead_AndAModForBepInEx6IsSaidOnce()
    {
        Spt41();
        Dll("BepInEx/plugins", "Good", uses: [("BepInEx", "BaseUnityPlugin"), ("Assembly-CSharp", "Player")]);
        Dll("BepInEx/plugins", "New", uses: [("BepInEx.Core", "BasePlugin"), ("System.Runtime", "Object")]);

        Assert.True(ClientLoadCheck.CanRun(_root));
        var finding = Assert.Single(ClientLoadCheck.Run(_root));
        Assert.Equal((ClientLoadProblem.ForBepInEx6, "New.dll"), (finding.Problem, Path.GetFileName(finding.Plugin)));
    }
}
