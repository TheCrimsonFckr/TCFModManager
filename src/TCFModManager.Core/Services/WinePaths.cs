using System.Runtime.InteropServices;

namespace TCFModManager.Core.Services;

// One Linux folder can be on several drives of a Wine prefix (X:\ and Z:\home\me under Proton).
// Compares paths by the Linux path behind them. On Windows nothing here ever matches.
public static class WinePaths
{
    /// <summary>The Linux path behind a path, links resolved, or null outside Wine or when there is none.</summary>
    public static string? ToHost(string? path)
    {
        if (!WineHost.IsWine || string.IsNullOrWhiteSpace(path)) return null;

        try
        {
            var name = Native.wine_get_unix_file_name(Path.GetFullPath(path));
            if (name == IntPtr.Zero) return null;

            try
            {
                return Marshal.PtrToStringUTF8(name);
            }
            finally
            {
                Native.HeapFree(Native.GetProcessHeap(), 0, name);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException
                                       or ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    public static bool Same(string? a, string? b) => IsSame(ToHost(a), ToHost(b));

    public static bool IsInside(string? path, string? folder) => RelativeTo(ToHost(path), ToHost(folder)) is not null;

    /// <summary>A path written as if under <paramref name="folder"/> when it is inside it on another drive; otherwise as given.</summary>
    public static string AsSeenFrom(string path, string folder)
    {
        if (ToHost(path) is not { } hostPath || ToHost(folder) is not { } hostFolder) return path;
        if (IsSame(hostPath, hostFolder)) return folder;

        return RelativeTo(hostPath, hostFolder) is { } relative
            ? Path.Combine(folder, relative.Replace('/', Path.DirectorySeparatorChar))
            : path;
    }

    internal static bool IsSame(string? hostA, string? hostB) =>
        hostA is not null && hostB is not null && string.Equals(Trim(hostA), Trim(hostB), StringComparison.Ordinal);

    // The part of a Linux path below a folder, or null when it isn't inside it.
    internal static string? RelativeTo(string? hostPath, string? hostFolder)
    {
        if (hostPath is null || hostFolder is null) return null;

        var root = Trim(hostFolder) + "/";
        return hostPath.Length > root.Length && hostPath.StartsWith(root, StringComparison.Ordinal) ? hostPath[root.Length..] : null;
    }

    private static string Trim(string hostPath) => hostPath.TrimEnd('/');

    private static class Native
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr wine_get_unix_file_name(string path);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        public static extern IntPtr GetProcessHeap();

        [DllImport("kernel32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool HeapFree(IntPtr heap, uint flags, IntPtr memory);
    }
}
