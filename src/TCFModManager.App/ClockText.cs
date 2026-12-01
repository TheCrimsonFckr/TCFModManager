using System.Globalization;

namespace TCFModManager.App;

internal static class ClockText
{
    private const string TimePattern = "HH:mm";

    public static string Time(DateTimeOffset at) => at.ToLocalTime().ToString(TimePattern, CultureInfo.CurrentCulture);

    public static string DateAndTime(DateTimeOffset at) => DateAndTime(at.ToLocalTime().DateTime);

    public static string DateAndTime(DateTime at) =>
        at.ToString(CultureInfo.CurrentCulture.DateTimeFormat.ShortDatePattern + " " + TimePattern, CultureInfo.CurrentCulture);
}
