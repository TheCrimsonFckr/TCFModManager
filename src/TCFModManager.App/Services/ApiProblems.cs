using System.Globalization;
using System.Net.Http;
using TCFModManager.App.Localization;
using TCFModManager.Core.Services;
using TCFModManager.Core.SpModApi;

namespace TCFModManager.App.Services;

//
// What the user is told when a call to sp-mod.com fails.
//
// Five view models each carried the same three sentences, sixteen copies in all, because every page
// that talks to the catalog ends in the same catch triple. The cost was never the duplication - it
// was that rewording one meant finding the other fifteen, and missing one left the app describing
// the same failure two ways.
//
// This deliberately words the exception rather than replacing the catch blocks: which exceptions a
// page catches is its own decision and stays where it is.
//
public static class ApiProblems
{
    //
    // Rate limiting is checked first because SpModApiRateLimitedException derives from
    // SpModApiException - which is also why this improves three call sites for free. Browse,
    // Downloads and the app updater only ever caught the base type, so a rate limit reached them
    // worded as a generic "sp-mod.com error" with a status code in it. They now say how long to
    // wait, without their catch clauses changing at all.
    //
    public static string Describe(Exception ex) => ex switch
    {
        SpModApiRateLimitedException { Why: SpModHold.SwitchedOff } => SwitchedOff,

        SpModApiRateLimitedException { Why: not SpModHold.RateLimit, Until: { } until } held => HeldUp(held.Why, until),

        SpModApiRateLimitedException { Until: { } until } limited when SpModRateLimit.WaitFor(limited) is null =>
            string.Format(CultureInfo.CurrentCulture, Strings.Api_PausedUntilFormat, Clock(until)),

        SpModApiRateLimitedException limited => string.Format(
            CultureInfo.CurrentCulture,
            Strings.Api_RateLimitedFormat,
            limited.RetryAfter?.TotalSeconds ?? 30),

        SpModApiException => string.Format(CultureInfo.CurrentCulture, Strings.Api_ErrorFormat, ex.Message),

        DownloadHttpException download => DownloadProblems.Failed(download),

        DownloadBrokenException broken => DownloadProblems.Broken(broken),

        HttpRequestException => string.Format(CultureInfo.CurrentCulture, Strings.Api_NetworkErrorFormat, ex.Message),

        _ => string.Format(CultureInfo.CurrentCulture, Strings.Api_UnreachableFormat, ex.Message),
    };

    // The same sentence for a failure that arrives without its exception; null when nothing holds requests back.
    public static string? Paused =>
        AppServices.SpModApi.Traffic.Usage.IsOff ? SwitchedOff
        : AppServices.SpModApi.Traffic.Held is { } held ? HeldUp(held.Why, held.Until)
        : null;

    // Requests are switched off, and where to switch them on again.
    public static string SwitchedOff =>
        LocalizationService.Text(Strings.Api_SwitchedOffFormat, Strings.Nav_Options, Strings.Options_UsageHeader);

    private static string HeldUp(SpModHold why, DateTimeOffset until)
    {
        var sent = AppServices.SpModApi.Traffic.Usage.Total;
        return why switch
        {
            SpModHold.Refused => LocalizationService.Text(Strings.Api_RefusedUntilFormat, Clock(until)),
            SpModHold.DayLimit => LocalizationService.Text(Strings.Api_DayLimitFormat, sent, Clock(until), SpModBudget.Stops),
            SpModHold.AutomaticLimit => LocalizationService.Text(Strings.Api_AutomaticLimitFormat, sent, Clock(until)),
            SpModHold.NotCarriedOn => Strings.Api_NotCarriedOn,
            _ => LocalizationService.Text(Strings.Api_PausedUntilFormat, Clock(until)),
        };
    }

    // What failed, and the pause when that is why.
    public static string AndPaused(string failed) =>
        Paused is { } paused ? string.Join(Strings.Common_SentenceSeparator, failed, paused) : failed;

    // Rounded up to the minute, so the time shown is never one sp-mod still refuses at.
    public static string Clock(DateTimeOffset until)
    {
        var minute = until.AddMinutes(1).AddTicks(-1);
        return minute - DateTimeOffset.Now < TimeSpan.FromHours(12) ? ClockText.Time(minute) : ClockText.DateAndTime(minute);
    }
}
