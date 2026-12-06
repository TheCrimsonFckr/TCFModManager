using System.Windows;
using System.Windows.Threading;
using TCFModManager.App.Views;
using TCFModManager.Core.Services;

namespace TCFModManager.App;

//
// OPEN-87 C-Q4: the splash window first, then the main window once its start page is ready. The main
// window is shown cloaked, so its pages load and draw behind the splash, and is uncloaked when the start
// page says it is ready (AppServices.Startup.Ready). Where it can't be cloaked (Wine, or DWM refusing),
// it opens straight away with the startup checklist over it and the splash closes.
//
internal static class StartupWindows
{
    private static readonly TimeSpan RevealAnyway = TimeSpan.FromSeconds(60);

    private static SplashWindow? _splash;
    private static Window? _main;
    private static bool _cloaked;
    private static DispatcherTimer? _revealTimer;

    public static void ShowSplash()
    {
        _splash = new SplashWindow();
        _splash.Show();
        Paint();
    }

    public static void Paint() =>
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));

    public static void ShowMain(Window main)
    {
        _main = main;
        AppServices.Startup.Ready += (_, _) => Reveal();

        var hide = _splash is not null && !WineHost.IsWine;
        var maximized = hide && main.WindowState == WindowState.Maximized;
        if (hide)
        {
            main.ShowActivated = false;
            if (maximized) main.WindowState = WindowState.Normal;
            main.SourceInitialized += (_, _) => _cloaked = DwmWindow.Cloak(main, true);
        }

        main.Show();

        if (hide)
        {
            main.ShowActivated = true;
            if (maximized) main.WindowState = WindowState.Maximized;
        }

        if (!_cloaked)
        {
            if (hide) AppLog.Info("Startup", "couldn't hide the main window behind the splash; showing the checklist in it");
            AppServices.Startup.ShowInWindow();
            CloseSplash();
            if (hide) main.Activate();
            return;
        }

        _revealTimer = new DispatcherTimer(RevealAnyway, DispatcherPriority.Normal, (_, _) =>
        {
            AppLog.Warn("Startup", $"the start page wasn't ready after {RevealAnyway.TotalSeconds:0}s; showing the window with the checklist in it");
            AppServices.Startup.ShowInWindow();
            Reveal();
        }, Dispatcher.CurrentDispatcher);
    }

    public static void Reveal()
    {
        _revealTimer?.Stop();
        _revealTimer = null;

        if (_main is { } main && _cloaked)
        {
            _cloaked = false;
            DwmWindow.Cloak(main, false);
            WindowActivation.BringForward(main);
        }

        CloseSplash();
    }

    private static void CloseSplash()
    {
        var splash = _splash;
        _splash = null;
        splash?.Close();
    }
}
