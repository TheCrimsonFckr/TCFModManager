using System.Runtime;
using System.Windows.Threading;
using TCFModManager.App.Behaviors;
using TCFModManager.App.Behaviors.Markup;
using TCFModManager.App.ViewModels;
using TCFModManager.Core.Services;

namespace TCFModManager.App.Services;

//
// OPEN-88 MEM4: once the window has been in the tray or minimised for five minutes, gives back what
// only an open window needs - the cached pictures and Installed's two views that aren't showing - and
// then compacts the heap once. Each comes back as it is next needed.
//
public static class LetGoWhenAway
{
    private static readonly DispatcherTimer Timer = new() { Interval = TimeSpan.FromMinutes(5) };

    private static bool _hooked;

    public static void SetAway(bool away)
    {
        if (!_hooked)
        {
            Timer.Tick += (_, _) =>
            {
                Timer.Stop();
                LetGo();
            };
            _hooked = true;
        }

        if (away) Timer.Start();
        else Timer.Stop();
    }

    private static void LetGo()
    {
        ThumbnailLoader.Clear();
        PictureCache.Clear();
        InstalledViewModel.Current?.ReleaseHiddenViews();

        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);

        AppLog.Info("Memory", "let go after 5 minutes away");
        MemoryLog.Write("after letting go");
    }
}
