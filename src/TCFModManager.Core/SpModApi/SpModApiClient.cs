using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using TCFModManager.Core.Models;
using TCFModManager.Core.Services;
using TCFModManager.Core.Serialization;

namespace TCFModManager.Core.SpModApi;

// Typed client for the sp-mod.com /api/v0 mod/addon catalog API.
public sealed class SpModApiClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;

    public SpModTraffic Traffic { get; }

    public SpModApiClient(HttpClient? httpClient = null, SpModApiOptions? options = null, SpModTraffic? traffic = null)
    {
        Traffic = traffic ?? new SpModTraffic();
        options ??= new SpModApiOptions();
        _ownsHttpClient = httpClient is null;
        _http = httpClient ?? new HttpClient();
        _http.BaseAddress = new Uri(options.BaseUrl);
        _http.Timeout = options.Timeout;
        _http.DefaultRequestHeaders.Accept.Clear();
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(options.UserAgent);
    }

    // ---- General ----------------------------------------------------------------------------

    public async Task<bool> PingAsync(CancellationToken ct = default)
    {
        var data = await GetSingleAsync<PingResponse>(PingPath, null, ct).ConfigureAwait(false);
        return data?.Message == "pong";
    }

    // ---- Mods ---------------------------------------------------------------------------------

    public Task<PagedResult<Mod>> GetModsAsync(ModsQuery? query = null, CancellationToken ct = default) =>
        GetPagedAsync<Mod>("/api/v0/mods", query, ct);

    public Task<PagedResult<ModReleases>> GetModReleasesAsync(ModsQuery query, CancellationToken ct = default) =>
        GetPagedAsync<ModReleases>("/api/v0/mods", query, ct);

    public async Task<Mod> GetModAsync(string modId, string? fields = null, string? include = null, CancellationToken ct = default)
    {
        var query = new QueryParametersShim(fields, include);
        return await GetSingleAsync<Mod>($"/api/v0/mod/{Uri.EscapeDataString(modId)}", query, ct).ConfigureAwait(false)
               ?? throw NoData("mod");
    }

    public Task<PagedResult<ModVersion>> GetModVersionsAsync(string modId, ModVersionsQuery? query = null, CancellationToken ct = default) =>
        GetPagedAsync<ModVersion>($"/api/v0/mod/{Uri.EscapeDataString(modId)}/versions", query, ct);

    public async Task<ModVersion?> FindModVersionAsync(
        string modId, string version, CancellationToken ct = default, IProgress<TimeSpan>? waiting = null)
    {
        var page = await SpModRateLimit.RetryingAsync(
            () => GetModVersionsAsync(modId, new ModVersionsQuery { FilterVersion = version, PerPage = 5 }, ct),
            "FindModVersion", ct, waiting, Traffic.Clock).ConfigureAwait(false);

        return page.Data.FirstOrDefault(v => string.Equals(v.Version, version, StringComparison.Ordinal))
               ?? page.Data.FirstOrDefault(v => string.Equals(v.Version, version, StringComparison.OrdinalIgnoreCase))
               ?? page.Data.FirstOrDefault(v => ModVersionComparer.IsSame(v.Version, version));
    }

    // Checks a set of installed mods for updates against a target SPT version.
    // <param name="mods">Comma-separated identifier:version pairs, e.g. "5:1.2.0,com.example.mod:2.0.5".</param>
    // <param name="sptVersion">Target SPT version; must match a published version exactly.</param>
    public async Task<ModUpdateCheckResult> GetModUpdatesAsync(string mods, string sptVersion, CancellationToken ct = default)
    {
        var query = new KeyValuePair<string, string?>[] { new("mods", mods), new("spt_version", sptVersion) };
        return await GetSingleAsync<ModUpdateCheckResult>("/api/v0/mods/updates", query, ct).ConfigureAwait(false)
               ?? throw NoData("mods/updates");
    }

    // Resolves the dependency tree for one or more mod versions, keyed by "identifier:version".
    public async Task<Dictionary<string, List<DependencyNode>>> GetModDependenciesAsync(string mods, string sptVersion, CancellationToken ct = default)
    {
        var query = new KeyValuePair<string, string?>[] { new("mods", mods), new("spt_version", sptVersion) };
        return await GetSingleAsync<Dictionary<string, List<DependencyNode>>>("/api/v0/mods/dependencies", query, ct).ConfigureAwait(false)
               ?? [];
    }

    public Task<FileTree> GetModVersionFileTreeAsync(string modId, string versionId, CancellationToken ct = default) =>
        GetSingleRequiredAsync<FileTree>(
            $"/api/v0/mod/{Uri.EscapeDataString(modId)}/versions/{Uri.EscapeDataString(versionId)}/file-tree", null, ct);

    // ---- Addons -------------------------------------------------------------------------------

    public Task<PagedResult<Addon>> GetAddonsAsync(AddonsQuery? query = null, CancellationToken ct = default) =>
        GetPagedAsync<Addon>("/api/v0/addons", query, ct);

    public Task<PagedResult<AddonReleases>> GetAddonReleasesAsync(AddonsQuery query, CancellationToken ct = default) =>
        GetPagedAsync<AddonReleases>("/api/v0/addons", query, ct);

    public Task<Addon> GetAddonAsync(string addonId, string? fields = null, string? include = null, CancellationToken ct = default) =>
        GetSingleRequiredAsync<Addon>($"/api/v0/addon/{Uri.EscapeDataString(addonId)}", new QueryParametersShim(fields, include), ct);

    public Task<PagedResult<AddonVersion>> GetAddonVersionsAsync(string addonId, AddonVersionsQuery? query = null, CancellationToken ct = default) =>
        GetPagedAsync<AddonVersion>($"/api/v0/addon/{Uri.EscapeDataString(addonId)}/versions", query, ct);

    public Task<FileTree> GetAddonVersionFileTreeAsync(string addonId, string versionId, CancellationToken ct = default) =>
        GetSingleRequiredAsync<FileTree>(
            $"/api/v0/addon/{Uri.EscapeDataString(addonId)}/versions/{Uri.EscapeDataString(versionId)}/file-tree", null, ct);

    // Resolves the mods required by one or more addon versions.
    public async Task<Dictionary<string, List<DependencyNode>>> GetAddonDependenciesAsync(string addons, string sptVersion, CancellationToken ct = default)
    {
        var query = new KeyValuePair<string, string?>[] { new("addons", addons), new("spt_version", sptVersion) };
        return await GetSingleAsync<Dictionary<string, List<DependencyNode>>>("/api/v0/addons/dependencies", query, ct).ConfigureAwait(false)
               ?? [];
    }

    // ---- SPT versions ---------------------------------------------------------------------------

    public Task<PagedResult<SptVersion>> GetSptVersionsAsync(SptVersionsQuery? query = null, CancellationToken ct = default) =>
        GetPagedAsync<SptVersion>("/api/v0/spt/versions", query, ct);

    // ---- Internals ------------------------------------------------------------------------------

    private sealed class PingResponse
    {
        public string? Message { get; set; }
    }

    // Wraps fields/include as query parameters without a dedicated query type.
    private sealed class QueryParametersShim(string? fields, string? include) : IEnumerable<KeyValuePair<string, string?>>
    {
        public IEnumerator<KeyValuePair<string, string?>> GetEnumerator()
        {
            if (fields is not null) yield return new("fields", fields);
            if (include is not null) yield return new("include", include);
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private async Task<PagedResult<T>> GetPagedAsync<T>(string path, IEnumerable<KeyValuePair<string, string?>>? query, CancellationToken ct)
    {
        var json = await SendAsync(path, query, ct).ConfigureAwait(false);
        return JsonSerializer.Deserialize<PagedResult<T>>(json, SpModJson.Options)
               ?? new PagedResult<T>();
    }

    private async Task<T?> GetSingleAsync<T>(string path, IEnumerable<KeyValuePair<string, string?>>? query, CancellationToken ct)
    {
        var json = await SendAsync(path, query, ct).ConfigureAwait(false);
        var envelope = JsonSerializer.Deserialize<ApiResponse<T>>(json, SpModJson.Options);
        return envelope is null ? default : envelope.Data;
    }

    private async Task<T> GetSingleRequiredAsync<T>(string path, IEnumerable<KeyValuePair<string, string?>>? query, CancellationToken ct)
    {
        var data = await GetSingleAsync<T>(path, query, ct).ConfigureAwait(false);
        return data ?? throw NoData(path);
    }

    private async Task<string> SendAsync(string path, IEnumerable<KeyValuePair<string, string?>>? query, CancellationToken ct)
    {
        var url = BuildUrl(path, query);
        try
        {
            return await Traffic.TrackAsync(() => SendNowAsync(path, url, ct), ct).ConfigureAwait(false);
        }
        catch (SpModApiRateLimitedException ex) when (ex.NotSent)
        {
            SpModRequestLog.Api(url).NotSent(ex.Until, ex.Why, Traffic.Usage.Total);
            throw;
        }
    }

    private const string PingPath = "/api/v0/ping";

    // How long an answered ping says that a 403 is only for the one address.
    private static readonly TimeSpan TakenForOpen = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan RefusedFor = TimeSpan.FromHours(24);

    private readonly SemaphoreSlim _pinging = new(1, 1);
    private DateTimeOffset _openAt;

    // Whether a 403 is for everything this connection asks: the plainest request there is gets one too.
    private async Task<bool> IsConnectionRefusedAsync(string path, CancellationToken ct)
    {
        if (path == PingPath) return true;

        await _pinging.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Traffic.Clock.GetUtcNow() - _openAt < TakenForOpen || Traffic.Usage.IsOff) return false;
            if (Traffic.Held is { Why: SpModHold.Refused }) return true;

            Count(PingPath);
            Traffic.SentWithoutWaiting();
            var asked = SpModRequestLog.Api(PingPath);
            try
            {
                using var response = await _http.GetAsync(PingPath, ct).ConfigureAwait(false);
                await response.Content.LoadIntoBufferAsync(ct).ConfigureAwait(false);
                asked.Answered(response, Traffic.Requests);
                if (response.StatusCode == HttpStatusCode.Forbidden) return true;
                if (response.IsSuccessStatusCode) _openAt = Traffic.Clock.GetUtcNow();
                return false;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                asked.Failed(ex);
                return false;
            }
        }
        finally
        {
            _pinging.Release();
        }
    }

    private void Count(string path)
    {
        SpModRequestLog.Write(Traffic.Requests.Sent(path));
        Traffic.Usage.Sent();
    }

    private async Task<string> SendNowAsync(string path, string url, CancellationToken ct)
    {
        Traffic.StopWhenOff();
        Count(path);
        var asked = SpModRequestLog.Api(url);

        HttpResponseMessage? answer = null;
        string body;
        try
        {
            answer = await _http.GetAsync(url, ct).ConfigureAwait(false);
            body = await answer.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            answer?.Dispose();
            asked.Failed(ex);
            throw;
        }

        using var response = answer;
        if (SpModRequestLog.RemainingIn(response) is { } remaining) Traffic.Requests.Remaining(remaining);
        asked.Answered(response, Traffic.Requests);

        if (response.IsSuccessStatusCode) return body;

        string? code = null;
        string? message = null;
        try
        {
            var error = JsonSerializer.Deserialize<ApiErrorResponse>(body, SpModJson.Options);
            if (error is not null)
            {
                code = error.Code;
                if (!string.IsNullOrWhiteSpace(error.Message)) message = error.Message;
            }
        }
        catch (JsonException)
        {
            // Not a well-formed error envelope; the status is all there is.
        }

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var now = Traffic.Clock.GetUtcNow();
            TimeSpan? retryAfter = response.Headers.RetryAfter?.Delta
                ?? (response.Headers.RetryAfter?.Date is { } date ? date - (response.Headers.Date ?? now) : null);
            throw new SpModApiRateLimitedException(code, message ?? StatusText(response.StatusCode), retryAfter)
            {
                Until = now + SpModRateLimit.PauseFor(retryAfter),
            };
        }

        if (response.StatusCode == HttpStatusCode.Forbidden && await IsConnectionRefusedAsync(path, ct).ConfigureAwait(false))
        {
            throw new SpModApiRateLimitedException(code, message ?? StatusText(response.StatusCode), RefusedFor)
            {
                Why = SpModHold.Refused,
                Until = Traffic.Clock.GetUtcNow() + RefusedFor,
            };
        }

        if (message is null)
        {
            message = StatusText(response.StatusCode);
            AppLog.Warn("SpModApi", $"{url} failed: {message}");
        }

        throw new SpModApiException(response.StatusCode, code, message);
    }

    // For an answer with no message of its own: the status, which reads the same in every language.
    private static string StatusText(HttpStatusCode status) => $"HTTP {(int)status}";

    private static SpModApiException NoData(string what)
    {
        AppLog.Warn("SpModApi", $"the answer for {what} had no data");
        return new SpModApiException(HttpStatusCode.OK, null, StatusText(HttpStatusCode.OK));
    }

    private static string BuildUrl(string path, IEnumerable<KeyValuePair<string, string?>>? query)
    {
        if (query is null) return path;

        var sb = new StringBuilder(path);
        var first = true;
        foreach (var (key, value) in query)
        {
            if (value is null) continue;
            sb.Append(first ? '?' : '&');
            first = false;
            sb.Append(Uri.EscapeDataString(key)).Append('=').Append(Uri.EscapeDataString(value));
        }

        return sb.ToString();
    }

    // Writes the count of the requests sent since the last one, for use on exit.
    public void LogRequestCount() => SpModRequestLog.Write(Traffic.Requests.Take());

    public void Dispose()
    {
        if (_ownsHttpClient) _http.Dispose();
    }
}
