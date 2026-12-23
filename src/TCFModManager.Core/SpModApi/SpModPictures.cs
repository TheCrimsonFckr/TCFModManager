using System.Diagnostics.CodeAnalysis;

namespace TCFModManager.Core.SpModApi;

public static class SpModPictures
{
    public static bool Available => false;

    public static bool CanLoad([NotNullWhen(true)] string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && (Available || !IsSpMod(uri));

    private static bool IsSpMod(Uri uri) =>
        uri.Host.Equals("sp-mod.com", StringComparison.OrdinalIgnoreCase)
        || uri.Host.EndsWith(".sp-mod.com", StringComparison.OrdinalIgnoreCase);
}
