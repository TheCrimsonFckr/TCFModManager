using System.Globalization;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Threading;
using TCFModManager.App.Behaviors;
using TCFModManager.App.Localization;
using TCFModManager.App.Services;
using TCFModManager.App.Views;
using TCFModManager.Core.ServerMap;
using TCFModManager.Core.Services;

namespace TCFModManager.App;

public partial class App : Application
{
    // Set when another copy is already running from this folder, so this one leaves no trace.
    private bool _secondCopy;

    // OPEN-102 S9: closing before anything in data\ has been read, so nothing is written there either.
    private bool _closedForStep;

    private bool _reportingCrash;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        StartupTimeline.Mark(StartupPoint.OnStartup);

        //
        // First, before anything reads or writes Data\. A second launch from the same folder asks
        // the running copy to show its window and goes no further (D11).
        //
        // The window is created at the end of this method rather than through StartupUri, which
        // would open it even for a copy that is on its way out.
        //
        AppUpdateInstaller.WaitForPreviousCopy(e.Args);
        StartupTimeline.Mark(StartupPoint.WaitedForPreviousCopy);

        var quickPlay = DesktopShortcut.IsQuickPlay(e.Args);

        if (!SingleInstance.Claim(
                () => Dispatcher.BeginInvoke(ShowMainWindow),
                () => Dispatcher.BeginInvoke(AppNavigation.QuickPlayFromShortcut),
                quickPlay))
        {
            _secondCopy = true;
            AppLog.Flush();
            Shutdown();
            return;
        }
        StartupTimeline.Mark(StartupPoint.SingleInstanceClaimed);

        var needsStep = SteppedUpdate.IsNeeded();
        var install = needsStep ? new SettingsService().Load().SptInstallPath : AppServices.SptEnvironment.InstallPath;
        AppLog.Start(
            $"{AppVersion.Current}, SPT install: {install ?? "(not set)"}",
            new SettingsService().Load().DebugMode);
        WineLaunch.DropHostDotnetRoot();
        StartupTimeline.LogStarted();
        StartupTimeline.Mark(StartupPoint.LogStarted);

        // Before the theme and before any string is read, so the first frame is drawn in the right
        // language rather than re-read a moment later.
        AppLanguage.ApplyStored();

        // Subscribes the source every {loc:Str} binding reads from, so a language chosen before any
        // page has been opened still reaches the bindings made afterwards.
        _ = LocalizationService.Instance;

        ApplyElementLanguage();
        StartupTimeline.Mark(StartupPoint.Language);

        // Before the main window exists, so it is painted in the right theme rather than repainted a
        // moment after it opens. Following the OS needs a real window and is set up in MainWindow.
        AppTheme.ApplyStored();

        // Every CardExpander grows and shrinks as it opens and closes (OPEN-26 S3).
        ExpanderMotion.Register();

        // Any text can be copied: right-click it, or Ctrl+C over it (OPEN-61).
        CopyText.Register();

        // Size of text and icons (OPEN-80).
        WindowScaling.Register();
        UiScaleKeys.Register();

        // Animations at the display's refresh rate rather than WPF's default 60 (OPEN-26).
        Motion.ApplyFrameRate();
        StartupTimeline.Mark(StartupPoint.ThemeAndBehaviours);

        // OPEN-102 S9: before AppServices, whose first use reads data\.
        if (needsStep && !StartsWithoutTheStep())
        {
            _closedForStep = true;
            AppLog.Flush();
            Shutdown();
            return;
        }

        // The first window (OPEN-87 C-Q4): the startup checklist, while the rest of this runs and the
        // main window loads behind it.
        AppServices.Startup.Preparing();
        StartupWindows.ShowSplash();
        StartupTimeline.Mark(StartupPoint.SplashShown);

        var tidy = new SettingsService().Load();
        if (!tidy.BetaLeftoversTidied)
        {
            BetaLeftovers.Tidy(AppPaths.StagingDirectory, AppPaths.DataDirectory);
            tidy.BetaLeftoversTidied = true;
            new SettingsService().Save(tidy);
        }

        // So the install buttons know from the first frame whether they are skipping mod pages.
        AppServices.ModPageGate.Refresh();

        // Before the window is built, so the sidebar is drawn with the right items rather than
        // gaining one a moment after it opens.
        AppServices.FootprintGate.Refresh();
        AppServices.ServerPageGate.Refresh();
        StartupTimeline.Mark(StartupPoint.PageGates);

        // Reports how a self-update went (the script doing the swap runs after the previous process
        // is gone, so its own log is the only record of it) and clears out the staged files.
        AppUpdateInstaller.SweepAfterStartup();
        StartupTimeline.Mark(StartupPoint.AppUpdateSweep);

        var pruneInstall = SptInstallationService.ToGameRoot(new SettingsService().Load().SptInstallPath);

        // An install the app was stopped in the middle of last time is recorded as partly installed
        // before any page reads the records, so its card says so (OPEN-12 F1, see InstallJournal).
        var unfinishedInstalls = 0;
        if (!string.IsNullOrWhiteSpace(pruneInstall))
        {
            // Records from before the install folder was moved or renamed belong to it still.
            AppServices.InstallManifest.AdoptMovedInstall(pruneInstall);
            unfinishedInstalls = AppServices.ModInstall.RecoverInterruptedInstalls(pruneInstall).Count;
        }
        StartupTimeline.Mark(StartupPoint.InstallRecovery);
        AppServices.Startup.Prepared(unfinishedInstalls);
        StartupWindows.Paint();

        // Removed mods whose time is up under Keep removed mods are deleted from the install's holding
        // folder (D27) - off the UI thread, since a large held mod takes a moment to delete.
        if (!string.IsNullOrWhiteSpace(pruneInstall))
        {
            _ = Task.Run(() =>
            {
                try
                {
                    var pruned = AppServices.ModInstall.PruneRemoved(pruneInstall, DateTimeOffset.Now);
                    if (pruned > 0) AppLog.Info("Remove", $"cleared {pruned} held removal(s) past Keep removed mods");
                }
                catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
                {
                    AppLog.Warn("Remove", $"couldn't clear old removals: {ex.Message}");
                }
            });
        }

        _ = Task.Run(() => AppServices.PublishProfilePlaylists(AppServices.ModLists.Load()));

        // Shows unhandled dispatcher exceptions instead of crashing/hanging silently.
        DispatcherUnhandledException += OnDispatcherUnhandledException;

        // Catches anything thrown off the UI thread, which the dispatcher handler never sees.
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            AppLog.Error("App", "Unhandled exception", args.ExceptionObject as Exception);
            AppLog.Flush();
            CrashFile.Write(args.ExceptionObject as Exception, DateTimeOffset.Now);
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            AppLog.Error("App", "Unobserved task exception", args.Exception);
            args.SetObserved();
        };

        // Signing out or shutting Windows down closes the window like anything else, and that close
        // has to end the app rather than hide it in the tray.
        SessionEnding += (_, _) => AppTray.MarkQuitting();

        // Before the window, so a launch that came from clicking a notification opens on Installed.
        UpdateToasts.Initialize(e.Args, new SettingsService().Load().UpdateNotifications.Enabled);
        StartupTimeline.Mark(StartupPoint.UpdateToasts);

        var window = new MainWindow();
        StartupTimeline.Mark(StartupPoint.WindowBuilt);
        MainWindow = window;
        StartupWindows.ShowMain(window);
        StartupTimeline.Mark(StartupPoint.WindowShown);

        if (CrashFile.Take() is { } lastCrash)
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => OfferLastCrash(lastCrash));

        // After the window's Loaded, which attaches the navigation and opens the start page.
        if (quickPlay) Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, AppNavigation.QuickPlayFromShortcut);

        // The first check is one interval from now, never at launch (R2). A no-op while it's off.
        AppServices.UpdateWatcher.Start();

        // A no-op unless the page is on and the user agreed to report to this server (D9).
        AppServices.ServerMapReporter.Start();
        AppServices.Sharing.Start();
        AppServices.SpModUsage.Start();
        StartupTimeline.Mark(StartupPoint.OnStartupDone);
    }

    // With no other window open, closing this one would end the app under the default mode.
    private bool StartsWithoutTheStep()
    {
        var mode = ShutdownMode;
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            return SteppedUpdateWindow.StartsAnyway();
        }
        finally
        {
            ShutdownMode = mode;
        }
    }

    private static void OfferLastCrash(LastCrash crash)
    {
        try
        {
            ReportProblemWindow.Open(
                ProblemFacts.Context(ProblemSource.PreviousCrash, exceptionText: crash.Text),
                crash.At);
        }
        catch (Exception ex)
        {
            AppLog.Error("App", "Couldn't offer the last crash's report", ex);
        }
    }

    // Another launch of the exe from this folder asked for the window.
    private void ShowMainWindow()
    {
        if (MainWindow is { } window) WindowActivation.BringForward(window);
    }

    //
    // WPF gives every element a Language of en-US regardless of what Windows is set to, and that is
    // what a StringFormat binding reads for its dates and numbers. Without this, a machine set to
    // en-GB or de-DE still renders every bound date in the US order - and the app's own rule that
    // dates and numbers follow the regional setting would be silently untrue everywhere in XAML.
    //
    // Reads CurrentCulture, the regional setting, not CurrentUICulture: the chosen language moves
    // the text and nothing else.
    //
    private static void ApplyElementLanguage()
    {
        try
        {
            var tag = CultureInfo.CurrentCulture.IetfLanguageTag;
            if (string.IsNullOrWhiteSpace(tag)) return;

            FrameworkElement.LanguageProperty.OverrideMetadata(
                typeof(FrameworkElement),
                new FrameworkPropertyMetadata(XmlLanguage.GetLanguage(tag)));
        }
        catch (Exception ex)
        {
            // Dates in the wrong order are worth a line in the log. They are not worth refusing to
            // start over.
            AppLog.Warn("Language", $"couldn't set the element language: {ex.Message}");
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_secondCopy || _closedForStep)
        {
            base.OnExit(e);
            return;
        }

        AppServices.DownloadQueue.Remember();
        AppServices.UpdateWatcher.Stop();
        AppServices.ServerMapReporter.Stop();
        AppServices.Sharing.Stop();
        AppTray.Dispose();
        UpdateToasts.RemoveMessages();
        DependencyBadgeLoader.Flush();
        ModInstallService.RemoveWorkFolderIfEmpty(AppServices.SptEnvironment.InstallPath);
        AppServices.SpModApi.LogRequestCount();
        AppServices.SpModUsage.Stop();
        AppLog.Info("App", "Shutting down");
        AppLog.Flush();
        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppLog.Error("App", "Unhandled UI exception", e.Exception);
        e.Handled = true;

        if (!_reportingCrash)
        {
            _reportingCrash = true;
            try
            {
                ReportProblemWindow.Open(ProblemFacts.Context(ProblemSource.Crash, e.Exception));
                return;
            }
            catch (Exception ex)
            {
                AppLog.Error("App", "Couldn't show the problem report", ex);
            }
            finally
            {
                _reportingCrash = false;
            }
        }

        //
        // Keyed like everything else, and safe to be: Get falls back to the key itself rather than
        // throwing, so even a failure inside the language stack leaves a readable dialog.
        //
        MessageBox.Show(
            LocalizationService.Text(Strings.App_CrashMessageFormat, e.Exception.Message, AppLog.CurrentFile),
            Strings.App_CrashTitle,
            MessageBoxButton.OK,
            MessageBoxImage.Error);
    }
}
