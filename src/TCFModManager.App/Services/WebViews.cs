using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using TCFModManager.Core.Services;

namespace TCFModManager.App.Services;

//
// The one WebView2 environment the app's embedded pages share: sp-mod's comments in a mod's details
// (OPEN-12 A9) and the sp-mod sign-in window (OPEN-76).
//
// Its profile (cookies - so an sp-mod sign-in lasts) lives in Data\WebView2 with the rest of this
// app's data. Anything that uses a web view asks IsAvailable first and falls back to the browser
// without one: the WebView2 runtime ships with Windows 11 and current Windows 10, but can be missing
// on an old or stripped-down install.
//
public static class WebViews
{
    private static bool? _available;
    private static Task<CoreWebView2Environment>? _environment;
    private static Task<CoreWebView2CookieManager?>? _cookies;
    private static CoreWebView2Controller? _cookieController;
    private static int _cookieUsers;
    private static readonly ConditionalWeakTable<WebView2, object> FollowingUiScale = new();

    public static bool IsAvailable
    {
        get
        {
            if (_available is { } known) return known;

            try
            {
                _available = !string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString());
            }
            catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or DllNotFoundException or FileNotFoundException or BadImageFormatException or System.Runtime.InteropServices.COMException)
            {
                AppLog.Info("WebView", $"no WebView2 runtime: {ex.Message}");
                _available = false;
            }

            return _available.Value;
        }
    }

    private static Task<CoreWebView2Environment> EnvironmentAsync() =>
        _environment ??= CoreWebView2Environment.CreateAsync(
            browserExecutableFolder: null,
            userDataFolder: Path.Combine(AppPaths.DataDirectory, "webView2"));

    /// <summary>Starts <paramref name="view"/> on the shared environment. False when it could not
    /// start, in which case the caller falls back to the browser.</summary>
    public static async Task<bool> InitializeAsync(WebView2 view)
    {
        if (!IsAvailable) return false;

        try
        {
            var isNew = view.CoreWebView2 is null;
            if (isNew) await view.EnsureCoreWebView2Async(await EnvironmentAsync());
            if (view.CoreWebView2 is not { } core) return false;
            if (isNew) core.NavigationStarting += (_, e) => AppServices.SpModPages.Opened(e.Uri);

            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            FollowUiScale(view);
            return true;
        }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            AppLog.Warn("WebView", $"could not start a web view: {ex.Message}");
            return false;
        }
    }

    private static void FollowUiScale(WebView2 view)
    {
        view.ZoomFactor = UiScale.Factor;

        if (FollowingUiScale.TryGetValue(view, out _)) return;
        FollowingUiScale.Add(view, view);

        void Apply(object? sender, EventArgs e) => view.ZoomFactor = UiScale.Factor;

        if (view.IsLoaded) UiScale.Changed += Apply;

        view.Loaded += (_, _) =>
        {
            view.ZoomFactor = UiScale.Factor;
            UiScale.Changed -= Apply;
            UiScale.Changed += Apply;
        };
        view.Unloaded += (_, _) => UiScale.Changed -= Apply;
    }

    public static bool CookieReaderOpen => _cookieController is not null;

    /// <summary>The processes the shared environment runs; none when no web view has started.</summary>
    public static IReadOnlyList<int> ProcessIds()
    {
        if (_environment is not { IsCompletedSuccessfully: true } started) return [];

        try
        {
            return [.. started.Result.GetProcessInfos().Select(p => p.ProcessId)];
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            AppLog.Debug("WebView", $"could not list the web view processes: {ex.Message}");
            return [];
        }
    }

    /// <summary>Whether any web view has ever run here; before that there are no cookies to read.</summary>
    public static bool HasProfile => Directory.Exists(Path.Combine(AppPaths.DataDirectory, "webView2"));

    /// <summary>The shared profile's cookies, read through a hidden web view on the main window. Null
    /// without the runtime or when it could not start. Every call is paired with ReleaseCookies, which
    /// closes the hidden web view once nothing is using it.</summary>
    public static async Task<CoreWebView2CookieManager?> CookiesAsync()
    {
        _cookieUsers++;
        var cookies = await (_cookies ??= StartCookiesAsync());
        if (cookies is null) _cookies = null;
        return cookies;
    }

    public static void ReleaseCookies()
    {
        if (_cookieUsers > 0) _cookieUsers--;
        if (_cookieUsers > 0 || _cookies is not { IsCompleted: true }) return;

        _cookies = null;
        if (_cookieController is not { } controller) return;

        _cookieController = null;
        try
        {
            controller.Close();
            AppLog.Debug("WebView", "cookie reader closed");
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            AppLog.Debug("WebView", $"could not close the cookie reader: {ex.Message}");
        }
    }

    private static async Task<CoreWebView2CookieManager?> StartCookiesAsync()
    {
        if (!IsAvailable || Application.Current?.MainWindow is not { } window) return null;

        try
        {
            var handle = new WindowInteropHelper(window).EnsureHandle();
            _cookieController = await (await EnvironmentAsync()).CreateCoreWebView2ControllerAsync(handle);
            _cookieController.IsVisible = false;
            return _cookieController.CoreWebView2.CookieManager;
        }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            AppLog.Warn("WebView", $"could not start the cookie reader: {ex.Message}");
            return null;
        }
    }

    /// <summary>An sp-mod page - the only pages a web view here navigates to; anything else opens in the browser.</summary>
    public static bool IsSpModPage(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttps &&
        (uri.Host.Equals("sp-mod.com", StringComparison.OrdinalIgnoreCase) ||
         uri.Host.EndsWith(".sp-mod.com", StringComparison.OrdinalIgnoreCase));

    /// <summary>A page the sp-mod sign-in window may show: sp-mod, or Discord for sp-mod's Sign in
    /// with Discord (OPEN-76 R-S7).</summary>
    public static bool IsSignInPage(Uri uri) =>
        IsSpModPage(uri) ||
        (uri.Scheme == Uri.UriSchemeHttps &&
         (uri.Host.Equals("discord.com", StringComparison.OrdinalIgnoreCase) ||
          uri.Host.EndsWith(".discord.com", StringComparison.OrdinalIgnoreCase)));
}
