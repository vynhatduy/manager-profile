using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Infrastructure.Automation;

public sealed class RemoteNodeClient : IRemoteNodeClient
{
    private const string ApiKeyHeader = "X-API-Key";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly HttpClient _httpClient;

    public RemoteNodeClient(HttpClient? httpClient = null)
    {
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
    }

    public async Task<RemoteNodeHealthResult> CheckHealthAsync(RemoteNode node, CancellationToken cancellationToken = default)
    {
        if (!TryBuildUri(node, "/api/v1/health", out var uri, out var error))
        {
            return new RemoteNodeHealthResult(false, error!);
        }

        var sw = Stopwatch.StartNew();
        try
        {
            using var req = CreateRequest(HttpMethod.Get, uri!, node.ApiKey);
            using var resp = await _httpClient.SendAsync(req, cancellationToken).ConfigureAwait(false);
            sw.Stop();

            if (!resp.IsSuccessStatusCode)
            {
                var errText = await ReadErrorAsync(resp, cancellationToken).ConfigureAwait(false);
                return new RemoteNodeHealthResult(
                    false,
                    $"HTTP {(int)resp.StatusCode}: {errText}",
                    LatencyMs: sw.ElapsedMilliseconds,
                    StatusCode: (int)resp.StatusCode);
            }

            var payload = await resp.Content.ReadFromJsonAsync<HealthPayload>(JsonOptions, cancellationToken).ConfigureAwait(false);
            return new RemoteNodeHealthResult(
                true,
                $"Healthy (v{payload?.Version ?? "?"}, {payload?.ActiveSessions ?? 0} active, {sw.ElapsedMilliseconds} ms).",
                payload?.Version,
                payload?.ActiveSessions ?? 0,
                sw.ElapsedMilliseconds,
                (int)resp.StatusCode);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new RemoteNodeHealthResult(false, $"Health check failed: {ex.Message}", LatencyMs: sw.ElapsedMilliseconds);
        }
    }

    public async Task<(bool Success, string Message, IReadOnlyList<RemoteProfileSummary> Profiles, int StatusCode)> ListProfilesAsync(
        RemoteNode node,
        CancellationToken cancellationToken = default)
    {
        if (!TryBuildUri(node, "/api/v1/profiles", out var uri, out var error))
        {
            return (false, error!, [], 0);
        }

        try
        {
            using var req = CreateRequest(HttpMethod.Get, uri!, node.ApiKey);
            using var resp = await _httpClient.SendAsync(req, cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                var errText = await ReadErrorAsync(resp, cancellationToken).ConfigureAwait(false);
                return (false, $"HTTP {(int)resp.StatusCode}: {errText}", [], (int)resp.StatusCode);
            }

            var items = await resp.Content.ReadFromJsonAsync<List<ProfilePayload>>(JsonOptions, cancellationToken).ConfigureAwait(false) ?? [];
            var summaries = items
                .Select(i => new RemoteProfileSummary(i.Id, i.Name, i.BrowserEngine, i.Status))
                .ToArray();
            return (true, $"Loaded {summaries.Length} remote profile(s).", summaries, (int)resp.StatusCode);
        }
        catch (Exception ex)
        {
            return (false, $"Failed to list remote profiles: {ex.Message}", [], 0);
        }
    }

    public async Task<RemoteActionResult> StartProfileAsync(
        RemoteNode node,
        Guid profileId,
        bool headless = true,
        CancellationToken cancellationToken = default)
    {
        if (!TryBuildUri(node, $"/api/v1/profiles/{profileId:D}/start", out var uri, out var error))
        {
            return new RemoteActionResult(false, error!);
        }

        try
        {
            using var req = CreateRequest(HttpMethod.Post, uri!, node.ApiKey);
            req.Content = JsonContent.Create(new { headless }, options: JsonOptions);
            using var resp = await _httpClient.SendAsync(req, cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                var errText = await ReadErrorAsync(resp, cancellationToken).ConfigureAwait(false);
                return new RemoteActionResult(false, $"HTTP {(int)resp.StatusCode}: {errText}", (int)resp.StatusCode);
            }

            var payload = await resp.Content.ReadFromJsonAsync<StartPayload>(JsonOptions, cancellationToken).ConfigureAwait(false);
            return new RemoteActionResult(
                true,
                $"Started remote profile (PID {payload?.Pid}, CDP {payload?.RemoteDebuggingPort}).",
                (int)resp.StatusCode,
                payload?.Pid,
                payload?.RemoteDebuggingPort,
                payload?.WsEndpoint);
        }
        catch (Exception ex)
        {
            return new RemoteActionResult(false, $"Failed to start remote profile: {ex.Message}");
        }
    }

    public async Task<RemoteActionResult> StopProfileAsync(
        RemoteNode node,
        Guid profileId,
        CancellationToken cancellationToken = default)
    {
        if (!TryBuildUri(node, $"/api/v1/profiles/{profileId:D}/stop", out var uri, out var error))
        {
            return new RemoteActionResult(false, error!);
        }

        try
        {
            using var req = CreateRequest(HttpMethod.Post, uri!, node.ApiKey);
            using var resp = await _httpClient.SendAsync(req, cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                var errText = await ReadErrorAsync(resp, cancellationToken).ConfigureAwait(false);
                return new RemoteActionResult(false, $"HTTP {(int)resp.StatusCode}: {errText}", (int)resp.StatusCode);
            }

            return new RemoteActionResult(true, "Stopped remote profile.", (int)resp.StatusCode);
        }
        catch (Exception ex)
        {
            return new RemoteActionResult(false, $"Failed to stop remote profile: {ex.Message}");
        }
    }

    private static HttpRequestMessage CreateRequest(HttpMethod method, Uri uri, string? apiKey)
    {
        var req = new HttpRequestMessage(method, uri);
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            req.Headers.TryAddWithoutValidation(ApiKeyHeader, apiKey.Trim());
        }

        return req;
    }

    private static bool TryBuildUri(RemoteNode node, string path, out Uri? uri, out string? error)
    {
        uri = null;
        error = null;
        if (node is null || string.IsNullOrWhiteSpace(node.BaseUrl))
        {
            error = "Remote node BaseUrl is empty.";
            return false;
        }

        if (!Uri.TryCreate(node.BaseUrl.Trim().TrimEnd('/') + path, UriKind.Absolute, out var parsed) ||
            (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
        {
            error = $"Invalid remote node URL: '{node.BaseUrl}'.";
            return false;
        }

        uri = parsed;
        return true;
    }

    private static async Task<string> ReadErrorAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        try
        {
            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(body) ? (resp.ReasonPhrase ?? "Request failed") : body.Trim();
        }
        catch
        {
            return resp.ReasonPhrase ?? "Request failed";
        }
    }

    private sealed record HealthPayload(string Status, string Version, int ActiveSessions);
    private sealed record ProfilePayload(Guid Id, string Name, BrowserEngineType BrowserEngine, ProfileStatus Status);
    private sealed record StartPayload(Guid ProfileId, int Pid, int RemoteDebuggingPort, string WsEndpoint);
}
