using System.Net.Http.Headers;

namespace TCFModManager.Core.SpModApi;

//
// When sp-mod made an answer, by its own clock, and how old it was when it arrived. Cloudflare hands
// out saved copies, which can be a quarter of an hour old or more.
//
public sealed record SpModCopy(DateTimeOffset MadeAt, TimeSpan Age)
{
    // Null when the answer doesn't say.
    internal static SpModCopy? Of(HttpResponseMessage response)
    {
        if (response.Headers.Date is not { } sent) return null;

        if (response.Headers.Age is not { } age)
        {
            if (!IsSaved(response.Headers)) age = TimeSpan.Zero;
            else if (response.Content.Headers.LastModified is { } saved && saved <= sent) age = sent - saved;
            else return null;
        }

        return new SpModCopy(sent - age, age);
    }

    private static bool IsSaved(HttpResponseHeaders headers) =>
        headers.TryGetValues("cf-cache-status", out var values) && values.First() is "HIT" or "STALE" or "UPDATING" or "REVALIDATED";
}
