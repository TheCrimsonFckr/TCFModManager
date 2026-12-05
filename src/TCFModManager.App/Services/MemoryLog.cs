using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Threading;
using TCFModManager.App.Behaviors;
using TCFModManager.App.Behaviors.Markup;
using TCFModManager.Core.Services;

namespace TCFModManager.App.Services;

//
// OPEN-88 MEM0: a line in the log saying how much memory the app holds and where - two minutes after
// the window opens, every 30 minutes after that, and each time the window goes away (tray or
// minimised) or comes back.
//
public static class MemoryLog
{
    private static readonly DispatcherTimer Settled = new() { Interval = TimeSpan.FromMinutes(2) };
    private static readonly DispatcherTimer Every = new() { Interval = TimeSpan.FromMinutes(30) };

    private static bool? _away;

    // Called once the main window has loaded.
    public static void Start()
    {
        Settled.Tick += (_, _) =>
        {
            Settled.Stop();
            Write("settled");
        };
        Every.Tick += (_, _) => Write("every 30 min");

        Settled.Start();
        Every.Start();
    }

    public static void SetAway(bool away)
    {
        if (_away == away) return;

        var first = _away is null;
        _away = away;
        if (!first) Write(away ? "window away" : "window back");
    }

    public static void Write(string when)
    {
        try
        {
            var gc = GC.GetGCMemoryInfo();
            var loh = gc.GenerationInfo.Length > 3 ? gc.GenerationInfo[3].SizeAfterBytes : 0;
            using var self = Process.GetCurrentProcess();
            var thumbs = ThumbnailLoader.Held();
            var pictures = PictureCache.Held();
            var (webProcesses, webBytes) = WebViewProcesses();

            AppLog.Info("Memory",
                $"{when}: managed {Mb(GC.GetTotalMemory(false))} (heap {Mb(gc.HeapSizeBytes)}, LOH {Mb(loh)}, {GC.CollectionCount(2)} gen2), " +
                $"private {Mb(self.PrivateMemorySize64)}, working set {Mb(self.WorkingSet64)}; " +
                $"thumbnails {thumbs.Small} ({Mb(thumbs.SmallBytes)}), large {thumbs.Large} ({Mb(thumbs.LargeBytes)}); " +
                $"pictures {pictures.Count} ({Mb(pictures.Bytes)}); " +
                $"web views: cookie reader {OnOff(WebViews.CookieReaderOpen)}, sp-mod actions {OnOff(SpModActionsFlyout.HasWebView)}, " +
                $"comments {ModCommentsView.OpenCount}, {webProcesses} process(es) {Mb(webBytes)}");
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            AppLog.Debug("Memory", $"could not read the figures: {ex.Message}");
        }
    }

    private static (int Count, long Bytes) WebViewProcesses()
    {
        var count = 0;
        long bytes = 0;

        foreach (var id in WebViews.ProcessIds())
        {
            try
            {
                using var process = Process.GetProcessById(id);
                bytes += process.PrivateMemorySize64;
                count++;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
            {
                AppLog.Debug("Memory", $"web view process {id}: {ex.Message}");
            }
        }

        return (count, bytes);
    }

    private static string Mb(long bytes) => $"{bytes / 1048576.0:0} MB";

    private static string OnOff(bool open) => open ? "open" : "closed";
}
