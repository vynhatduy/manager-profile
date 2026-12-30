using System.Diagnostics;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Phones;

namespace ManagerProfile.Infrastructure.Phones;

/// <summary>
/// Streams byte-level image pull progress directly from the Docker Engine API
/// (<c>POST /images/create</c>) over Unix Domain Socket (Linux/macOS) or Named Pipe (Windows).
/// Zero external NuGet dependencies.
/// </summary>
public sealed class DockerEngineImagePullClient : IDockerImagePullClient, IDisposable
{
    public const string DefaultUnixSocketPath = "/var/run/docker.sock";
    public const string DefaultWindowsPipeName = "docker_engine";

    private static readonly TimeSpan DefaultEmitInterval = TimeSpan.FromMilliseconds(80);
    private static readonly TimeSpan PipeConnectTimeout = TimeSpan.FromSeconds(5);

    private readonly Func<string?> _dockerHostProvider;
    private readonly Func<bool> _isWindows;
    private readonly Func<string, bool> _socketFileExists;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly TimeSpan _emitInterval;
    private readonly HttpMessageHandler? _customHandler;
    private readonly object _clientLock = new();
    private HttpClient? _cachedClient;
    private string? _cachedEndpointKey;
    private bool _disposed;

    public DockerEngineImagePullClient(
        Func<string?>? dockerHostProvider = null,
        Func<bool>? isWindowsPredicate = null,
        Func<string, bool>? socketFileExistsPredicate = null,
        Func<DateTimeOffset>? utcNowProvider = null,
        TimeSpan? emitInterval = null,
        HttpMessageHandler? httpMessageHandler = null)
    {
        _dockerHostProvider = dockerHostProvider ?? (() => Environment.GetEnvironmentVariable("DOCKER_HOST"));
        _isWindows = isWindowsPredicate ?? OperatingSystem.IsWindows;
        _socketFileExists = socketFileExistsPredicate ?? File.Exists;
        _utcNow = utcNowProvider ?? (() => DateTimeOffset.UtcNow);
        _emitInterval = emitInterval ?? DefaultEmitInterval;
        _customHandler = httpMessageHandler;
    }

    public async Task<DockerImagePullResult> PullImageAsync(
        string imageName,
        IProgress<RedroidSetupProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (string.IsNullOrWhiteSpace(imageName))
        {
            return new DockerImagePullResult(
                Success: false,
                Message: "Tên Docker image không được để trống.");
        }

        Uri requestUri;
        try
        {
            requestUri = DockerApiPullProgressParser.BuildCreateImageUri(imageName);
        }
        catch (Exception ex)
        {
            return new DockerImagePullResult(
                Success: false,
                Message: $"Tên Docker image không hợp lệ ('{imageName}'): {ex.Message}",
                ErrorDetail: ex.Message);
        }

        HttpClient client;
        if (_customHandler is not null)
        {
            client = GetOrCreateCustomClient();
        }
        else
        {
            var endpoint = ResolveEndpoint(_dockerHostProvider(), _isWindows());
            if (!endpoint.IsSupportedLocalEndpoint)
            {
                return new DockerImagePullResult(
                    Success: false,
                    UsedFallbackNeeded: true,
                    Message: "DOCKER_HOST không phải socket/pipe cục bộ — chuyển sang Docker CLI.");
            }

            if (endpoint.Kind == DockerEndpointKind.UnixSocket && !_socketFileExists(endpoint.Address))
            {
                return new DockerImagePullResult(
                    Success: false,
                    UsedFallbackNeeded: true,
                    Message: $"Không tìm thấy Docker socket '{endpoint.Address}' — chuyển sang Docker CLI.");
            }

            client = GetOrCreateSocketClient(endpoint);
        }

        HttpResponseMessage response;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, requestUri);
            response = await client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new DockerImagePullResult(
                Success: false,
                WasCancelled: true,
                Message: "Đã hủy tải hệ điều hành Android.");
        }
        catch (Exception ex) when (IsTransportUnavailableException(ex))
        {
            return new DockerImagePullResult(
                Success: false,
                UsedFallbackNeeded: true,
                Message: $"Không thể kết nối Docker Engine API ({ex.Message}) — chuyển sang Docker CLI.",
                ErrorDetail: ex.Message);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var rawBody = await ReadErrorBodySafeAsync(response, cancellationToken).ConfigureAwait(false);
                var detail = ExtractDockerErrorMessage(rawBody);
                return new DockerImagePullResult(
                    Success: false,
                    UsedFallbackNeeded: false,
                    Message: $"Không thể tải image Android '{imageName}' (HTTP {(int)response.StatusCode}): {detail}",
                    ErrorDetail: detail);
            }

            var parser = new DockerApiPullProgressParser(_utcNow);
            var stopwatch = Stopwatch.StartNew();
            var lastEmitAt = TimeSpan.MinValue;
            var lastCompletedLayers = -1;
            var lastIndeterminate = true;
            var lastPhaseVerb = string.Empty;

            try
            {
                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                using var reader = new StreamReader(stream, Encoding.UTF8);

                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                    if (line is null)
                    {
                        break;
                    }

                    if (!parser.TryParseLine(line, out var snap))
                    {
                        continue;
                    }

                    if (snap.HasError)
                    {
                        return new DockerImagePullResult(
                            Success: false,
                            UsedFallbackNeeded: false,
                            Message: snap.Message,
                            ErrorDetail: snap.ErrorMessage);
                    }

                    var nowElapsed = stopwatch.Elapsed;
                    var phaseVerb = ExtractPhaseKey(snap.Detail);
                    var isImportantTransition =
                        snap.CompletedLayers != lastCompletedLayers ||
                        snap.IsIndeterminate != lastIndeterminate ||
                        snap.Percentage >= 100d ||
                        !string.Equals(phaseVerb, lastPhaseVerb, StringComparison.Ordinal);

                    if (isImportantTransition || _emitInterval <= TimeSpan.Zero || (nowElapsed - lastEmitAt) >= _emitInterval)
                    {
                        lastEmitAt = nowElapsed;
                        lastCompletedLayers = snap.CompletedLayers;
                        lastIndeterminate = snap.IsIndeterminate;
                        lastPhaseVerb = phaseVerb;

                        progress?.Report(new RedroidSetupProgress(
                            Stage: RedroidSetupStage.PullingImage,
                            Percentage: snap.IsIndeterminate ? null : snap.Percentage,
                            DownloadedBytes: snap.DownloadedBytes > 0 ? snap.DownloadedBytes : null,
                            TotalBytes: snap.TotalBytes > 0 ? snap.TotalBytes : null,
                            Message: snap.Message,
                            Detail: snap.Detail,
                            SpeedBytesPerSecond: snap.SpeedBytesPerSecond,
                            Elapsed: nowElapsed));
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return new DockerImagePullResult(
                    Success: false,
                    WasCancelled: true,
                    Message: "Đã hủy tải hệ điều hành Android.");
            }
            catch (Exception ex)
            {
                return new DockerImagePullResult(
                    Success: false,
                    UsedFallbackNeeded: false,
                    Message: $"Đứt kết nối khi đang tải image Android '{imageName}': {ex.Message}",
                    ErrorDetail: ex.Message);
            }

            var finalSnap = parser.GetSnapshot();
            progress?.Report(new RedroidSetupProgress(
                Stage: RedroidSetupStage.PullingImage,
                Percentage: 100d,
                DownloadedBytes: finalSnap.TotalBytes > 0 ? finalSnap.TotalBytes : null,
                TotalBytes: finalSnap.TotalBytes > 0 ? finalSnap.TotalBytes : null,
                Message: $"Đã tải xong image Android '{imageName}'.",
                Detail: finalSnap.Detail,
                SpeedBytesPerSecond: null,
                Elapsed: stopwatch.Elapsed));

            return new DockerImagePullResult(
                Success: true,
                Message: $"Đã tải xong image Android '{imageName}'.");
        }
    }

    public static DockerLocalEndpoint ResolveEndpoint(string? dockerHost, bool isWindows)
    {
        if (string.IsNullOrWhiteSpace(dockerHost))
        {
            return isWindows
                ? new DockerLocalEndpoint(DockerEndpointKind.NamedPipe, DefaultWindowsPipeName)
                : new DockerLocalEndpoint(DockerEndpointKind.UnixSocket, DefaultUnixSocketPath);
        }

        var trimmed = dockerHost.Trim();
        if (trimmed.StartsWith("unix://", StringComparison.OrdinalIgnoreCase))
        {
            if (isWindows)
            {
                return new DockerLocalEndpoint(DockerEndpointKind.Unsupported, trimmed);
            }

            var path = trimmed["unix://".Length..];
            return string.IsNullOrWhiteSpace(path)
                ? new DockerLocalEndpoint(DockerEndpointKind.Unsupported, trimmed)
                : new DockerLocalEndpoint(DockerEndpointKind.UnixSocket, path);
        }

        if (trimmed.StartsWith("npipe://", StringComparison.OrdinalIgnoreCase))
        {
            if (!isWindows)
            {
                return new DockerLocalEndpoint(DockerEndpointKind.Unsupported, trimmed);
            }

            var pipeName = ExtractWindowsPipeName(trimmed);
            return string.IsNullOrWhiteSpace(pipeName)
                ? new DockerLocalEndpoint(DockerEndpointKind.Unsupported, trimmed)
                : new DockerLocalEndpoint(DockerEndpointKind.NamedPipe, pipeName);
        }

        return new DockerLocalEndpoint(DockerEndpointKind.Unsupported, trimmed);
    }

    public void Dispose()
    {
        lock (_clientLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _cachedClient?.Dispose();
            _cachedClient = null;
        }
    }

    private HttpClient GetOrCreateCustomClient()
    {
        lock (_clientLock)
        {
            _cachedClient ??= new HttpClient(_customHandler!, disposeHandler: false)
            {
                Timeout = Timeout.InfiniteTimeSpan,
            };
            return _cachedClient;
        }
    }

    private HttpClient GetOrCreateSocketClient(DockerLocalEndpoint endpoint)
    {
        var key = $"{endpoint.Kind}:{endpoint.Address}";
        lock (_clientLock)
        {
            if (_cachedClient is not null && string.Equals(_cachedEndpointKey, key, StringComparison.Ordinal))
            {
                return _cachedClient;
            }

            _cachedClient?.Dispose();
            var handler = new SocketsHttpHandler
            {
                UseProxy = false,
                AllowAutoRedirect = false,
                ConnectCallback = async (_, ct) => endpoint.Kind == DockerEndpointKind.UnixSocket
                    ? await ConnectUnixSocketAsync(endpoint.Address, ct).ConfigureAwait(false)
                    : await ConnectNamedPipeAsync(endpoint.Address, ct).ConfigureAwait(false),
            };

            _cachedEndpointKey = key;
            _cachedClient = new HttpClient(handler, disposeHandler: true)
            {
                Timeout = Timeout.InfiniteTimeSpan,
            };
            return _cachedClient;
        }
    }

    private static async Task<Stream> ConnectUnixSocketAsync(string socketPath, CancellationToken ct)
    {
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), ct).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static async Task<Stream> ConnectNamedPipeAsync(string pipeName, CancellationToken ct)
    {
        var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(PipeConnectTimeout);
        try
        {
            await pipe.ConnectAsync(linked.Token).ConfigureAwait(false);
            return pipe;
        }
        catch
        {
            pipe.Dispose();
            throw;
        }
    }

    private static string ExtractWindowsPipeName(string npipeUri)
    {
        var normalized = npipeUri["npipe://".Length..].Replace('\\', '/').TrimStart('/');
        const string pipePrefix = "./pipe/";
        const string barePrefix = "pipe/";
        if (normalized.StartsWith(pipePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return normalized[pipePrefix.Length..].Trim('/');
        }

        if (normalized.StartsWith(barePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return normalized[barePrefix.Length..].Trim('/');
        }

        return normalized.Trim('/');
    }

    private static bool IsTransportUnavailableException(Exception ex) =>
        ex is HttpRequestException or SocketException or IOException or UnauthorizedAccessException or PlatformNotSupportedException or TimeoutException ||
        (ex is OperationCanceledException && ex.InnerException is TimeoutException);

    private static async Task<string> ReadErrorBodySafeAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            return (await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).Trim();
        }
        catch
        {
            return response.ReasonPhrase ?? "Lỗi không xác định";
        }
    }

    private static string ExtractDockerErrorMessage(string rawBody)
    {
        if (string.IsNullOrWhiteSpace(rawBody))
        {
            return "Không có chi tiết lỗi từ Docker Engine API.";
        }

        try
        {
            using var doc = JsonDocument.Parse(rawBody);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("message", out var msg) &&
                msg.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(msg.GetString()))
            {
                return msg.GetString()!.Trim();
            }
        }
        catch (JsonException)
        {
        }

        return rawBody.Length > 300 ? $"{rawBody[..300]}..." : rawBody;
    }

    private static string ExtractPhaseKey(string detail)
    {
        var colon = detail.IndexOf(':');
        if (colon < 0)
        {
            return detail;
        }

        var tail = detail[(colon + 1)..].Trim();
        var paren = tail.IndexOf('(');
        return paren > 0 ? tail[..paren].Trim() : tail;
    }
}

public enum DockerEndpointKind
{
    Unsupported = 0,
    UnixSocket = 1,
    NamedPipe = 2,
}

public sealed record DockerLocalEndpoint(DockerEndpointKind Kind, string Address)
{
    public bool IsSupportedLocalEndpoint => Kind is DockerEndpointKind.UnixSocket or DockerEndpointKind.NamedPipe;
}
