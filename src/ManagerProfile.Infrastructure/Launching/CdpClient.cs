using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Fingerprint;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Infrastructure.Launching;

public sealed class CdpClient : ICdpClient
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly ClientWebSocket _webSocket = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly SemaphoreSlim _attachLock = new(1, 1);
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
    private CancellationTokenSource? _receiveCts;
    private Task? _receiveTask;
    private bool _connectedIsBrowserTarget;
    private string? _pageSessionId;
    private int _nextId;
    private int _closed;

    public CdpClient(HttpClient? httpClient = null)
    {
        if (httpClient is null)
        {
            _httpClient = new HttpClient(new SocketsHttpHandler
            {
                UseProxy = false,
                AllowAutoRedirect = false,
            })
            {
                Timeout = TimeSpan.FromSeconds(5),
            };
            _ownsHttpClient = true;
        }
        else
        {
            _httpClient = httpClient;
            _ownsHttpClient = false;
        }
    }

    public bool IsConnected => _webSocket.State == WebSocketState.Open && Volatile.Read(ref _closed) == 0;

    public async Task<CdpVersionInfo> WaitForEndpointAsync(
        int remoteDebuggingPort,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        if (remoteDebuggingPort is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(remoteDebuggingPort), remoteDebuggingPort, "Port must be between 1 and 65535.");
        }

        var url = $"http://127.0.0.1:{remoteDebuggingPort}/json/version";
        var deadline = DateTimeOffset.UtcNow + timeout;
        Exception? lastError = null;

        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                using var response = await _httpClient.GetAsync(url, cancellationToken).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    var info = ParseVersionJson(json);
                    if (!string.IsNullOrWhiteSpace(info.WebSocketDebuggerUrl))
                    {
                        return info;
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastError = ex;
            }

            await Task.Delay(100, cancellationToken).ConfigureAwait(false);
        }

        throw new TimeoutException(
            $"CDP endpoint '{url}' did not become ready within {timeout.TotalSeconds:F1}s.",
            lastError);
    }

    public async Task ConnectAsync(string webSocketDebuggerUrl, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(webSocketDebuggerUrl);
        if (!Uri.TryCreate(webSocketDebuggerUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != "ws" && uri.Scheme != "wss"))
        {
            throw new ArgumentException($"Invalid CDP WebSocket URL: '{webSocketDebuggerUrl}'.", nameof(webSocketDebuggerUrl));
        }

        await _webSocket.ConnectAsync(uri, cancellationToken).ConfigureAwait(false);
        _connectedIsBrowserTarget = uri.AbsolutePath.Contains("/devtools/browser/", StringComparison.OrdinalIgnoreCase);
        _pageSessionId = null;
        _receiveCts = new CancellationTokenSource();
        _receiveTask = Task.Run(() => ReceiveLoopAsync(_receiveCts.Token));
    }

    public Task<JsonElement> SendCommandAsync(
        string method,
        object? parameters = null,
        CancellationToken cancellationToken = default) =>
        SendCommandCoreAsync(method, parameters, sessionId: null, cancellationToken);

    private async Task<JsonElement> SendCommandCoreAsync(
        string method,
        object? parameters,
        string? sessionId,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        if (!IsConnected)
        {
            throw new InvalidOperationException("CDP WebSocket is not connected.");
        }

        var id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;

        var payload = JsonSerializer.SerializeToUtf8Bytes(new CdpRequestEnvelope
        {
            Id = id,
            SessionId = sessionId,
            Method = method,
            Params = parameters,
        }, SerializerOptions);

        try
        {
            await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await _webSocket
                    .SendAsync(payload.AsMemory(), WebSocketMessageType.Text, endOfMessage: true, cancellationToken)
                    .ConfigureAwait(false);
            }
            finally
            {
                _sendLock.Release();
            }

            using var registration = cancellationToken.Register(() =>
            {
                if (_pending.TryRemove(id, out var pendingTcs))
                {
                    pendingTcs.TrySetCanceled(cancellationToken);
                }
            });

            return await tcs.Task.ConfigureAwait(false);
        }
        catch
        {
            _pending.TryRemove(id, out _);
            throw;
        }
    }

    public async Task ApplyEmulationOverridesAsync(
        CdpEmulationOverrides overrides,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(overrides);

        var sessionId = await EnsurePageSessionIdAsync(cancellationToken).ConfigureAwait(false);

        if (!TimezoneLocaleHelper.IsAutoOrEmpty(overrides.TimezoneId))
        {
            await SendCommandCoreAsync(
                "Emulation.setTimezoneOverride",
                new { timezoneId = overrides.TimezoneId!.Trim() },
                sessionId,
                cancellationToken).ConfigureAwait(false);
        }

        if (!TimezoneLocaleHelper.IsAutoOrEmpty(overrides.Locale))
        {
            await SendCommandCoreAsync(
                "Emulation.setLocaleOverride",
                new { locale = overrides.Locale!.Trim() },
                sessionId,
                cancellationToken).ConfigureAwait(false);
        }

        if (overrides.Geolocation is not null)
        {
            await SendCommandCoreAsync(
                "Emulation.setGeolocationOverride",
                new
                {
                    latitude = overrides.Geolocation.Latitude,
                    longitude = overrides.Geolocation.Longitude,
                    accuracy = overrides.Geolocation.Accuracy,
                },
                sessionId,
                cancellationToken).ConfigureAwait(false);
        }

        if (!string.IsNullOrWhiteSpace(overrides.UserAgent))
        {
            var metadata = BuildUserAgentMetadata(overrides.FingerprintForMetadata);
            await SendCommandCoreAsync(
                "Emulation.setUserAgentOverride",
                new
                {
                    userAgent = overrides.UserAgent,
                    acceptLanguage = overrides.AcceptLanguage,
                    platform = overrides.Platform,
                    userAgentMetadata = metadata,
                },
                sessionId,
                cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task ApplyBlockedUrlsAsync(
        IReadOnlyList<string> urlPatterns,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(urlPatterns);
        var cleaned = urlPatterns
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (cleaned.Length == 0)
        {
            return;
        }

        var sessionId = await EnsurePageSessionIdAsync(cancellationToken).ConfigureAwait(false);
        await SendCommandCoreAsync("Network.enable", new { }, sessionId, cancellationToken).ConfigureAwait(false);
        await SendCommandCoreAsync("Network.setBlockedURLs", new { urls = cleaned }, sessionId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> PurgeMemoryAsync(CancellationToken cancellationToken = default)
    {
        if (!IsConnected)
        {
            return 0;
        }

        var purgedCount = 0;
        try
        {
            if (!_connectedIsBrowserTarget)
            {
                if (await PurgeSingleSessionAsync(sessionId: null, cancellationToken).ConfigureAwait(false))
                {
                    purgedCount++;
                }

                return purgedCount;
            }

            var targetsResult = await SendCommandCoreAsync("Target.getTargets", new { }, sessionId: null, cancellationToken)
                .ConfigureAwait(false);

            var pageTargetIds = new List<string>();
            if (targetsResult.ValueKind == JsonValueKind.Object &&
                targetsResult.TryGetProperty("targetInfos", out var infos) &&
                infos.ValueKind == JsonValueKind.Array)
            {
                foreach (var info in infos.EnumerateArray())
                {
                    var type = ReadString(info, "type");
                    var targetId = ReadString(info, "targetId");
                    if (string.Equals(type, "page", StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace(targetId))
                    {
                        pageTargetIds.Add(targetId);
                    }
                }
            }

            foreach (var targetId in pageTargetIds)
            {
                if (!IsConnected || cancellationToken.IsCancellationRequested)
                {
                    break;
                }

                try
                {
                    var attachResult = await SendCommandCoreAsync(
                        "Target.attachToTarget",
                        new { targetId, flatten = true },
                        sessionId: null,
                        cancellationToken).ConfigureAwait(false);

                    var sessionId = ReadString(attachResult, "sessionId");
                    if (!string.IsNullOrWhiteSpace(sessionId) &&
                        await PurgeSingleSessionAsync(sessionId, cancellationToken).ConfigureAwait(false))
                    {
                        purgedCount++;
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    // Target closed mid-purge; continue with remaining tabs.
                }
            }
        }
        catch
        {
            // Browser disconnected or closed while purging; never throw.
        }

        return purgedCount;
    }

    private async Task<bool> PurgeSingleSessionAsync(string? sessionId, CancellationToken cancellationToken)
    {
        try
        {
            await SendCommandCoreAsync(
                "Memory.forciblyPurgeJavaScriptMemory",
                new { },
                sessionId,
                cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (InvalidOperationException) when (!IsConnected)
        {
            return false;
        }
        catch
        {
            // Fallback to HeapProfiler.collectGarbage when Memory domain is unavailable on target.
            try
            {
                await SendCommandCoreAsync(
                    "HeapProfiler.collectGarbage",
                    new { },
                    sessionId,
                    cancellationToken).ConfigureAwait(false);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    private async Task<string?> EnsurePageSessionIdAsync(CancellationToken cancellationToken)
    {
        // Page-scoped domains (Emulation.*, Network.*) do not exist on Chrome's browser-level
        // WebSocket (/devtools/browser/...). Attach to the first page target with flatten=true.
        if (!_connectedIsBrowserTarget)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(_pageSessionId))
        {
            return _pageSessionId;
        }

        await _attachLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!string.IsNullOrWhiteSpace(_pageSessionId))
            {
                return _pageSessionId;
            }

            string? pageTargetId = null;
            var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(2);
            while (DateTimeOffset.UtcNow < deadline)
            {
                var targetsResult = await SendCommandCoreAsync("Target.getTargets", new { }, sessionId: null, cancellationToken)
                    .ConfigureAwait(false);
                if (targetsResult.ValueKind == JsonValueKind.Object &&
                    targetsResult.TryGetProperty("targetInfos", out var infos) &&
                    infos.ValueKind == JsonValueKind.Array)
                {
                    foreach (var info in infos.EnumerateArray())
                    {
                        var type = ReadString(info, "type");
                        if (string.Equals(type, "page", StringComparison.OrdinalIgnoreCase))
                        {
                            pageTargetId = ReadString(info, "targetId");
                            if (!string.IsNullOrWhiteSpace(pageTargetId))
                            {
                                break;
                            }
                        }
                    }
                }

                if (!string.IsNullOrWhiteSpace(pageTargetId))
                {
                    break;
                }

                await Task.Delay(50, cancellationToken).ConfigureAwait(false);
            }

            if (string.IsNullOrWhiteSpace(pageTargetId))
            {
                throw new InvalidOperationException("No active CDP page target was found to apply emulation/network overrides.");
            }

            var attachResult = await SendCommandCoreAsync(
                "Target.attachToTarget",
                new { targetId = pageTargetId, flatten = true },
                sessionId: null,
                cancellationToken).ConfigureAwait(false);

            var sessionId = ReadString(attachResult, "sessionId");
            if (string.IsNullOrWhiteSpace(sessionId))
            {
                throw new InvalidOperationException($"CDP Target.attachToTarget did not return a sessionId for target '{pageTargetId}'.");
            }

            _pageSessionId = sessionId;
            return sessionId;
        }
        finally
        {
            _attachLock.Release();
        }
    }

    public async Task CloseAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
        {
            return;
        }

        try
        {
            _receiveCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        if (_webSocket.State == WebSocketState.Open || _webSocket.State == WebSocketState.CloseReceived)
        {
            try
            {
                await _webSocket
                    .CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Closing", cancellationToken)
                    .WaitAsync(TimeSpan.FromSeconds(1), cancellationToken)
                    .ConfigureAwait(false);
            }
            catch
            {
            }
        }

        if (_receiveTask is not null)
        {
            try
            {
                await _receiveTask.WaitAsync(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
            }
            catch
            {
            }
        }

        FaultAllPending(new OperationCanceledException("CDP connection closed."));
        _webSocket.Dispose();
        _receiveCts?.Dispose();
        _sendLock.Dispose();
        _attachLock.Dispose();

        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }

    public ValueTask DisposeAsync() => new(CloseAsync());

    private async Task ReceiveLoopAsync(CancellationToken cancellationToken)
    {
        var buffer = new byte[16 * 1024];
        using var messageStream = new MemoryStream();

        try
        {
            while (!cancellationToken.IsCancellationRequested && _webSocket.State == WebSocketState.Open)
            {
                messageStream.SetLength(0);
                ValueWebSocketReceiveResult result;

                do
                {
                    result = await _webSocket.ReceiveAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        FaultAllPending(new IOException("CDP WebSocket closed by remote browser."));
                        return;
                    }

                    messageStream.Write(buffer, 0, result.Count);
                }
                while (!result.EndOfMessage);

                if (result.MessageType != WebSocketMessageType.Text || messageStream.Length == 0)
                {
                    continue;
                }

                DispatchMessage(messageStream.GetBuffer().AsSpan(0, (int)messageStream.Length));
            }
        }
        catch (OperationCanceledException)
        {
            FaultAllPending(new OperationCanceledException("CDP receive loop canceled."));
        }
        catch (Exception ex)
        {
            FaultAllPending(ex);
        }
    }

    private void DispatchMessage(ReadOnlySpan<byte> jsonBytes)
    {
        using var doc = JsonDocument.Parse(jsonBytes.ToArray());
        var root = doc.RootElement;

        if (!root.TryGetProperty("id", out var idProp) || !idProp.TryGetInt32(out var id))
        {
            // Ignore unsolicited CDP events (method notifications without id).
            return;
        }

        if (!_pending.TryRemove(id, out var tcs))
        {
            return;
        }

        if (root.TryGetProperty("error", out var errorProp))
        {
            var message = errorProp.TryGetProperty("message", out var msgProp) ? msgProp.GetString() : errorProp.GetRawText();
            tcs.TrySetException(new InvalidOperationException($"CDP command {id} failed: {message}"));
            return;
        }

        if (root.TryGetProperty("result", out var resultProp))
        {
            tcs.TrySetResult(resultProp.Clone());
            return;
        }

        tcs.TrySetResult(default);
    }

    private void FaultAllPending(Exception exception)
    {
        foreach (var kvp in _pending)
        {
            if (_pending.TryRemove(kvp.Key, out var tcs))
            {
                tcs.TrySetException(exception);
            }
        }
    }

    private static CdpVersionInfo ParseVersionJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var browser = ReadString(root, "Browser") ?? string.Empty;
        var wsUrl = ReadString(root, "webSocketDebuggerUrl") ?? string.Empty;
        var userAgent = ReadString(root, "User-Agent");
        var protocolVersion = ReadString(root, "Protocol-Version");

        return new CdpVersionInfo(browser, wsUrl, userAgent, protocolVersion);
    }

    private static object? BuildUserAgentMetadata(FingerprintProfile? fp)
    {
        if (fp is null || fp.SecChUaBrands.Count == 0)
        {
            return null;
        }

        var platformName = fp.TargetOs switch
        {
            FingerprintOs.Windows => "Windows",
            FingerprintOs.MacOS => "macOS",
            FingerprintOs.Linux => "Linux",
            _ => "Linux",
        };

        var platformVersion = fp.TargetOs switch
        {
            FingerprintOs.Windows => "15.0.0",
            FingerprintOs.MacOS => "14.5.0",
            FingerprintOs.Linux => "6.5.0",
            _ => "1.0.0",
        };

        var architecture = fp.TargetOs == FingerprintOs.MacOS &&
            fp.WebGl.UnmaskedRenderer.Contains("Apple M", StringComparison.OrdinalIgnoreCase)
                ? "arm"
                : "x86";

        return new
        {
            brands = fp.SecChUaBrands.Select(b => new { brand = b.Brand, version = b.Version }).ToArray(),
            fullVersionList = fp.SecChUaBrands.Select(b => new
            {
                brand = b.Brand,
                version = b.Brand == "Not_A Brand" ? "24.0.0.0" : fp.BrowserVersion,
            }).ToArray(),
            platform = platformName,
            platformVersion,
            architecture,
            model = string.Empty,
            mobile = false,
            bitness = "64",
        };
    }

    private static string? ReadString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String ? prop.GetString() : null;

    private sealed class CdpRequestEnvelope
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("sessionId")]
        public string? SessionId { get; set; }

        [JsonPropertyName("method")]
        public string Method { get; set; } = string.Empty;

        [JsonPropertyName("params")]
        public object? Params { get; set; }
    }
}
