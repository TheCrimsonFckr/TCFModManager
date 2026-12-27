using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TCFModManager.Core.ServerMap.Hosting;

public static partial class HostProfiles
{
    public static bool IsProfileId(string? id) => id is not null && ProfileId().IsMatch(id);

    [GeneratedRegex(@"^[0-9a-fA-F]{24}\z")]
    private static partial Regex ProfileId();

    public static DateTime? CreatedUtc(string directory, string id)
    {
        try
        {
            var info = new FileInfo(Path.Combine(directory, id + ".json"));
            return info.Exists ? info.CreationTimeUtc : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static ProfileRead Read(string directory, string id, long? since)
    {
        var file = Path.Combine(directory, id + ".json");

        try
        {
            var info = new FileInfo(file);
            if (!info.Exists) return new ProfileRead(ProfileReadState.Missing, null, null);

            var written = new DateTimeOffset(info.LastWriteTimeUtc).ToUnixTimeMilliseconds();
            if (since == written) return new ProfileRead(ProfileReadState.Unchanged, written, null);

            string text;
            using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
            {
                text = reader.ReadToEnd();
            }

            using (var document = JsonDocument.Parse(text))
            {
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                    return new ProfileRead(ProfileReadState.Busy, null, null);
            }

            return new ProfileRead(ProfileReadState.Found, written, text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new ProfileRead(ProfileReadState.Busy, null, null);
        }
    }
}

public enum ProfileReadState
{
    Found,
    Unchanged,
    Missing,
    Busy,
}

public sealed record ProfileRead(ProfileReadState State, long? Written, string? Json);
