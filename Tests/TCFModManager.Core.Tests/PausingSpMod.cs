using System.Net;
using System.Text;
using System.Text.Json;
using TCFModManager.Core.SpModApi;

namespace TCFModManager.Core.Tests;

// A stand-in for sp-mod that answers in the order given, repeating the last answer, and a clock that
// jumps over each wait and keeps a note of it.
internal sealed class PausingSpMod : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, int, HttpResponseMessage> _answer;

    public PausingSpMod(params Func<HttpResponseMessage>[] answers)
        : this((_, i) => answers[Math.Min(i, answers.Length - 1)]()) { }

    public PausingSpMod(Func<HttpRequestMessage, int, HttpResponseMessage> answer)
    {
        _answer = answer;
        Client = new SpModApiClient(new HttpClient(this), traffic: new SpModTraffic(Clock));
    }

    public SkippingClock Clock { get; } = new();

    public SpModApiClient Client { get; }

    public List<string> Asked { get; } = [];

    public List<DateTimeOffset> AskedAt { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        int number;
        lock (Asked)
        {
            number = Asked.Count;
            AskedAt.Add(Clock.Now);
            Asked.Add(Uri.UnescapeDataString(request.RequestUri!.PathAndQuery));
        }

        var response = _answer(request, number);
        response.Headers.Date ??= Clock.Now;
        return Task.FromResult(response);
    }

    // Cloudflare's own block: plain text, and how long it lasts.
    public static HttpResponseMessage Blocked(int? seconds)
    {
        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("error code: 1015") };
        if (seconds is { } s) response.Headers.TryAddWithoutValidation("Retry-After", s.ToString());
        return response;
    }

    public static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    // A page of listings: count of them on a full page, numbered on from the page before.
    public static HttpResponseMessage Page(int page, int pages, int count = 50) => Json(JsonSerializer.Serialize(new
    {
        success = true,
        data = Enumerable.Range((page - 1) * 50 + 1, count).Select(id => new { id, name = "Listing" }),
        meta = new { current_page = page, last_page = pages, per_page = 50, total = (pages - 1) * 50 + count },
    }));

    internal sealed class SkippingClock : TimeProvider
    {
        private readonly List<TimeSpan> _waits = [];

        public DateTimeOffset Now { get; set; } = new(2026, 12, 28, 19, 49, 27, TimeSpan.Zero);

        public bool HasWaited
        {
            get { lock (_waits) return _waits.Count > 0; }
        }

        // Reset to hold every wait until it is set again.
        public ManualResetEventSlim Running { get; } = new(true);

        // The waits of a second or more, leaving out the short rest between pages.
        public IReadOnlyList<TimeSpan> Waits
        {
            get { lock (_waits) return [.. _waits.Where(w => w >= TimeSpan.FromSeconds(1))]; }
        }

        public override DateTimeOffset GetUtcNow() => Now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            lock (_waits) _waits.Add(dueTime);
            Now += dueTime;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Running.Wait();
                callback(state);
            });
            return new Done();
        }

        private sealed class Done : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose() { }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
