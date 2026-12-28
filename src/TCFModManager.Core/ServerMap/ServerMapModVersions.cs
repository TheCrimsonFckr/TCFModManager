using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using TCFModManager.Core.Services;

namespace TCFModManager.Core.ServerMap;

public static class ServerMapAddon
{
    public const string PayloadFileName = "TCFMM.ServerMap.Payload.dll";

    public const string StubFolderName = "TCFMM.ServerMap";

    public const string StubFileName = "TCFMM.ServerMap.Stub.dll";
}

//
// The Server Map mod as installed on THIS machine: the payload under TCFModManager\ServerMap\ and,
// when it can be found, the stub in the server's user\mods. Versions are the ones each assembly
// was built with, so they agree with what the mod's own /hello reports.
//
public sealed record InstalledServerMapMod
{
    public required string PayloadPath { get; init; }

    public string? PayloadVersion { get; init; }

    public string? StubPath { get; init; }

    public string? StubVersion { get; init; }

    //
    // The stub is older than the payload beside it. 0.2.0 is where this starts to matter: an older
    // stub never passes on the caller's address, so a LAN-only server refuses everyone.
    //
    public bool StubBehindPayload => ServerMapModVersions.IsBehind(StubVersion, PayloadVersion);

    public bool Runs => StubPath is not null;
}

public static class ServerMapModVersions
{
    private static readonly string[] PayloadSegments = ["TCFModManager", "ServerMap", "payload"];

    // Where a server keeps user\mods, probed the same way DisabledModPaths finds mod containers.
    private static readonly string[][] ModsContainers =
    [
        ["SPT_Runtime", "user", "mods"],
        ["SPT", "user", "mods"],
        ["user", "mods"],
    ];

    public static string? PublishedAs(string? version) => version?.Split('+')[0].Trim() switch
    {
        "1.3.0" => "0.3.0",
        "1.3.1" => "0.3.1",
        var other => other,
    };

    // True when candidate is a newer release than installed. Unparsable either side is not behind:
    // the check never claims an update it cannot show.
    public static bool IsBehind(string? installed, string? candidate) =>
        SemanticVersion.Classify(installed, candidate) is VersionChangeKind.Patch
            or VersionChangeKind.Minor
            or VersionChangeKind.Major;

    //
    // Finds the payload by walking up from the app's own folder and the configured install, the way
    // the stub's loader finds it on the server - so the answer is the copy the server actually loads.
    // Null when this machine runs no Server Map mod.
    //
    public static InstalledServerMapMod? FindInstalled(string? sptInstallPath, string? appDirectory = null)
    {
        foreach (var start in new[] { appDirectory ?? AppContext.BaseDirectory, sptInstallPath })
        {
            if (FindPayload(start) is not { } payload) continue;

            // <SPT root>\TCFModManager\ServerMap\payload\x.dll -> <SPT root>
            var sptRoot = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(payload))));

            var stub = FindStub(sptInstallPath) ?? FindStub(sptRoot);

            return new InstalledServerMapMod
            {
                PayloadPath = payload,
                PayloadVersion = PublishedAs(VersionOf(payload)),
                StubPath = stub,
                StubVersion = stub is null ? null : PublishedAs(VersionOf(stub)),
            };
        }

        return null;
    }

    private static string? FindPayload(string? start)
    {
        if (string.IsNullOrWhiteSpace(start)) return null;

        try
        {
            for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
            {
                var candidate = Path.Combine([directory.FullName, .. PayloadSegments, ServerMapAddon.PayloadFileName]);
                if (File.Exists(candidate)) return candidate;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }

        return null;
    }

    private static string? FindStub(string? root)
    {
        if (string.IsNullOrWhiteSpace(root)) return null;

        foreach (var container in ModsContainers)
        {
            var candidate = Path.Combine([root, .. container, ServerMapAddon.StubFolderName, ServerMapAddon.StubFileName]);
            if (File.Exists(candidate)) return candidate;
        }

        return null;
    }

    //
    // The version an assembly was built as, read from its metadata without loading it: the
    // informational version (what the payload's /hello reports) with any "+commit" dropped, or the
    // assembly version when there is none. Null when the file is not a readable .NET assembly.
    //
    public static string? VersionOf(string assemblyPath)
    {
        try
        {
            using var stream = File.OpenRead(assemblyPath);
            using var pe = new PEReader(stream);
            if (!pe.HasMetadata) return null;

            var reader = pe.GetMetadataReader();

            foreach (var handle in reader.GetAssemblyDefinition().GetCustomAttributes())
            {
                var attribute = reader.GetCustomAttribute(handle);
                if (AttributeName(reader, attribute) != nameof(AssemblyInformationalVersionAttribute)) continue;

                var blob = reader.GetBlobReader(attribute.Value);
                if (blob.ReadUInt16() != 1) continue;

                var value = blob.ReadSerializedString();
                if (string.IsNullOrWhiteSpace(value)) continue;

                var plus = value.IndexOf('+');
                return (plus >= 0 ? value[..plus] : value).Trim();
            }

            var version = reader.GetAssemblyDefinition().Version;
            return $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException
                                       or InvalidOperationException)
        {
            return null;
        }
    }

    private static string? AttributeName(MetadataReader reader, CustomAttribute attribute)
    {
        if (attribute.Constructor.Kind == HandleKind.MemberReference)
        {
            var parent = reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent;
            if (parent.Kind == HandleKind.TypeReference)
                return reader.GetString(reader.GetTypeReference((TypeReferenceHandle)parent).Name);
        }
        else if (attribute.Constructor.Kind == HandleKind.MethodDefinition)
        {
            var type = reader.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor).GetDeclaringType();
            return reader.GetString(reader.GetTypeDefinition(type).Name);
        }

        return null;
    }
}
