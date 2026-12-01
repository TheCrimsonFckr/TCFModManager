using System.IO;
using System.Windows;
using Microsoft.Win32;
using TCFModManager.Core.Services;
using Windows.UI.ViewManagement;

namespace TCFModManager.App;

internal static class UiScale
{
    public const int Min = 100;
    public const int Max = 200;
    public const int Step = 25;

    public static readonly IReadOnlyList<int> Steps = [100, 125, 150, 175, 200];

    private static UISettings? _uiSettings;
    private static int _fixed;
    private static bool _matchesWindows;
    private static int _windowsTextSize;

    static UiScale()
    {
        (_fixed, _matchesWindows) = ReadSettings();
        _windowsTextSize = WatchWindowsTextSize() ?? ReadRegistryTextSize() ?? Min;
    }

    public static int Fixed => _fixed;

    public static bool MatchesWindows => _matchesWindows;

    public static int WindowsTextSize => _windowsTextSize;

    public static int Percent => _matchesWindows ? Math.Clamp(_windowsTextSize, Min, Max) : _fixed;

    public static double Factor => Percent / 100.0;

    public static event EventHandler? Changed;

    public static void SetFixed(int percent) => Apply(Snap(percent), false);

    public static void SetMatchesWindows() => Apply(_fixed, true);

    public static void StepUp() => Apply(Steps.FirstOrDefault(s => s > Percent, Max), false);

    public static void StepDown() => Apply(Steps.LastOrDefault(s => s < Percent, Min), false);

    public static void Reset() => Apply(Min, false);

    public static int Snap(int percent)
    {
        var clamped = Math.Clamp(percent, Min, Max);
        return Min + (int)Math.Round((clamped - Min) / (double)Step, MidpointRounding.AwayFromZero) * Step;
    }

    private static void Apply(int fixedPercent, bool matchesWindows)
    {
        if (fixedPercent == _fixed && matchesWindows == _matchesWindows) return;

        _fixed = fixedPercent;
        _matchesWindows = matchesWindows;

        try
        {
            var service = new SettingsService();
            var settings = service.Load();
            settings.UiScale = fixedPercent;
            settings.UiScaleMatchesWindows = matchesWindows;
            service.Save(settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("UiScale", $"couldn't save the size of text and icons: {ex.Message}");
        }

        AppLog.Info("UiScale", matchesWindows ? $"size follows Windows text size ({_windowsTextSize}%)" : $"size set to {fixedPercent}%");
        Changed?.Invoke(null, EventArgs.Empty);
    }

    private static (int Fixed, bool MatchesWindows) ReadSettings()
    {
        try
        {
            var settings = new SettingsService().Load();
            return (Snap(settings.UiScale), settings.UiScaleMatchesWindows);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (Min, false);
        }
    }

    private static int? WatchWindowsTextSize()
    {
        if (WineHost.IsWine) return null;

        try
        {
            _uiSettings = new UISettings();
            _uiSettings.TextScaleFactorChanged += OnTextScaleFactorChanged;
            return ToPercent(_uiSettings.TextScaleFactor);
        }
        catch (Exception ex)
        {
            AppLog.Warn("UiScale", $"couldn't read Windows text size: {ex.Message}");
            _uiSettings = null;
            return null;
        }
    }

    private static int? ReadRegistryTextSize()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Accessibility");
            return key?.GetValue("TextScaleFactor") is int percent and >= Min ? percent : null;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void OnTextScaleFactorChanged(UISettings sender, object args)
    {
        int percent;
        try
        {
            percent = ToPercent(sender.TextScaleFactor);
        }
        catch (Exception ex)
        {
            AppLog.Warn("UiScale", $"couldn't read Windows text size: {ex.Message}");
            return;
        }

        Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            if (percent == _windowsTextSize) return;

            _windowsTextSize = percent;
            AppLog.Info("UiScale", $"Windows text size changed to {percent}%");
            Changed?.Invoke(null, EventArgs.Empty);
        });
    }

    private static int ToPercent(double factor) => (int)Math.Round(factor * 100, MidpointRounding.AwayFromZero);
}
