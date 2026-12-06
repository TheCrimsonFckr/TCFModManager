using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace TCFModManager.App;

//
// OPEN-87 C-Q4: the two window attributes the startup uses. Cloaking keeps a shown window - its pages
// loading and drawing as normal - off the screen until it is uncloaked; the splash window asks for the
// rounded corners Windows 11 gives framed windows. Both report failure rather than throw, so a system
// without them (Windows 10 for corners, Wine for both) carries on without.
//
internal static class DwmWindow
{
    private const int DwmwaCloak = 13;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;

    public static bool Cloak(Window window, bool cloaked) =>
        Set(window, DwmwaCloak, cloaked ? 1 : 0);

    public static bool RoundCorners(Window window) =>
        Set(window, DwmwaWindowCornerPreference, DwmwcpRound);

    private static bool Set(Window window, int attribute, int value)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return false;

        try
        {
            return DwmSetWindowAttribute(handle, attribute, ref value, sizeof(int)) == 0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
