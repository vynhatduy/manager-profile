using System.Diagnostics;
using System.Net;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Validation;

namespace ManagerProfile.Infrastructure.Proxies;

public sealed class ProxyCheckerService : IProxyCheckerService
{
    private readonly ILocalProxyBridge _proxyBridge;
    private readonly IGeoIpProvider _geoIpProvider;
    private readonly IProxyRepository _proxyRepository;
    private readonly ProxyCheckerOptions _options;
    private readonly Func<WebProxy?, HttpMessageHandler> _handlerFactory;

    public ProxyCheckerService(
        ILocalProxyBridge proxyBridge,
        IProxyRepository proxyRepository,
        IGeoIpProvider? geoIpProvider = null,
        ProxyCheckerOptions? options = null,
        Func<WebProxy?, HttpMessageHandler>? handlerFactory = null)
    {
        ArgumentNullException.ThrowIfNull(proxyBridge);
        ArgumentNullException.ThrowIfNull(proxyRepository);

        _proxyBridge = proxyBridge;
        _proxyRepository = proxyRepository;
        _options = options ?? new ProxyCheckerOptions();
        _geoIpProvider = geoIpProvider ?? new IpWhoIsGeoIpProvider(_options.GeoIpEndpoint);
        _handlerFactory = handlerFactory ?? CreateDefaultHandler;
    }

    public async Task<ProxyCheckResult> CheckAsync(ProxyServer proxy, CancellationToken cancellationToken = default)
    {
        EntityValidator.ValidateProxy(proxy);
        var checkedAt = DateTimeOffset.UtcNow;
        IProxyBridgeSession? session = null;

        try
        {
            WebProxy? webProxy = null;
            if (proxy.ProxyType != ProxyType.Direct)
            {
                session = await _proxyBridge.StartAsync(proxy, cancellationToken).ConfigureAwait(false);
                webProxy = new WebProxy(session.LocalProxyUrl);
            }

            using var handler = _handlerFactory(webProxy);
            using var httpClient = new HttpClient(handler, disposeHandler: false)
            {
                Timeout = _options.Timeout,
            };

            var stopwatch = Stopwatch.StartNew();
            var geoInfo = await _geoIpProvider.LookupAsync(httpClient, cancellationToken).ConfigureAwait(false);
            stopwatch.Stop();

            return new ProxyCheckResult(
                IsOnline: true,
                LatencyMs: (int)Math.Max(0, stopwatch.ElapsedMilliseconds),
                ExitIp: geoInfo.Ip,
                CountryCode: geoInfo.CountryCode,
                Timezone: geoInfo.Timezone,
                Locale: geoInfo.Locale,
                ErrorMessage: null,
                CheckedAt: checkedAt);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new ProxyCheckResult(
                IsOnline: false,
                LatencyMs: null,
                ExitIp: null,
                CountryCode: null,
                Timezone: null,
                Locale: null,
                ErrorMessage: ex.Message,
                CheckedAt: checkedAt);
        }
        finally
        {
            if (session is not null)
            {
                await session.StopAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    public async Task<ProxyCheckResult> CheckAndUpdateAsync(ProxyServer proxy, CancellationToken cancellationToken = default)
    {
        var result = await CheckAsync(proxy, cancellationToken).ConfigureAwait(false);
        proxy.Status = result.IsOnline ? ProxyStatus.Online : ProxyStatus.Offline;
        proxy.LatencyMs = result.LatencyMs;
        proxy.LastCheckedAt = result.CheckedAt;

        if (result.IsOnline)
        {
            proxy.LastIp = result.ExitIp;
            proxy.CountryCode = result.CountryCode;
            proxy.Timezone = result.Timezone;
            proxy.Locale = result.Locale;
        }

        await _proxyRepository.UpdateAsync(proxy, cancellationToken).ConfigureAwait(false);
        return result;
    }

    public async Task<ProxyRotateResult> RotateIpAsync(Guid proxyId, CancellationToken cancellationToken = default)
    {
        var rotatedAt = DateTimeOffset.UtcNow;
        if (proxyId == Guid.Empty)
        {
            return new ProxyRotateResult(
                Success: false,
                ProxyId: proxyId,
                RotateResponseMessage: null,
                CheckResult: null,
                ErrorMessage: "Proxy ID không hợp lệ.",
                RotatedAtUtc: rotatedAt);
        }

        var proxy = await _proxyRepository.GetByIdAsync(proxyId, cancellationToken).ConfigureAwait(false);
        if (proxy is null)
        {
            return new ProxyRotateResult(
                Success: false,
                ProxyId: proxyId,
                RotateResponseMessage: null,
                CheckResult: null,
                ErrorMessage: $"Không tìm thấy proxy '{proxyId}'.",
                RotatedAtUtc: rotatedAt);
        }

        if (string.IsNullOrWhiteSpace(proxy.RotateIpUrl))
        {
            return new ProxyRotateResult(
                Success: false,
                ProxyId: proxyId,
                RotateResponseMessage: null,
                CheckResult: null,
                ErrorMessage: "Proxy này chưa cấu hình Link đổi IP (Rotate URL).",
                RotatedAtUtc: rotatedAt);
        }

        if (!Uri.TryCreate(proxy.RotateIpUrl.Trim(), UriKind.Absolute, out var rotateUri) ||
            (rotateUri.Scheme != Uri.UriSchemeHttp && rotateUri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrWhiteSpace(rotateUri.Host))
        {
            return new ProxyRotateResult(
                Success: false,
                ProxyId: proxyId,
                RotateResponseMessage: null,
                CheckResult: null,
                ErrorMessage: "Link đổi IP (Rotate URL) không hợp lệ; chỉ chấp nhận http:// hoặc https://.",
                RotatedAtUtc: rotatedAt);
        }

        string? responseSnippet = null;
        try
        {
            using var handler = _handlerFactory(null);
            using var httpClient = new HttpClient(handler, disposeHandler: false)
            {
                Timeout = _options.RotateTimeout,
            };

            using var response = await httpClient.GetAsync(rotateUri, cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            responseSnippet = string.IsNullOrWhiteSpace(body)
                ? null
                : body.Trim().Length > 512 ? body.Trim()[..512] : body.Trim();

            if (!response.IsSuccessStatusCode)
            {
                var statusError = $"Nhà cung cấp đổi IP trả về HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).";
                if (!string.IsNullOrWhiteSpace(responseSnippet))
                {
                    statusError = $"{statusError} {responseSnippet}";
                }

                return new ProxyRotateResult(
                    Success: false,
                    ProxyId: proxyId,
                    RotateResponseMessage: responseSnippet,
                    CheckResult: null,
                    ErrorMessage: statusError,
                    RotatedAtUtc: rotatedAt);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new ProxyRotateResult(
                Success: false,
                ProxyId: proxyId,
                RotateResponseMessage: null,
                CheckResult: null,
                ErrorMessage: $"Gọi Link đổi IP thất bại: {ex.Message}",
                RotatedAtUtc: rotatedAt);
        }

        proxy.LastRotatedAtUtc = DateTimeOffset.UtcNow;
        var checkResult = await CheckAndUpdateAsync(proxy, cancellationToken).ConfigureAwait(false);

        return new ProxyRotateResult(
            Success: checkResult.IsOnline,
            ProxyId: proxyId,
            RotateResponseMessage: responseSnippet,
            CheckResult: checkResult,
            ErrorMessage: checkResult.IsOnline
                ? null
                : $"Đã gửi lệnh đổi IP nhưng kiểm tra kết nối proxy sau khi xoay thất bại: {checkResult.ErrorMessage ?? "không phản hồi"}.",
            RotatedAtUtc: proxy.LastRotatedAtUtc.Value);
    }

    private static HttpMessageHandler CreateDefaultHandler(WebProxy? webProxy) =>
        new SocketsHttpHandler
        {
            Proxy = webProxy,
            UseProxy = webProxy is not null,
            AllowAutoRedirect = true,
            PooledConnectionLifetime = TimeSpan.FromMinutes(1),
        };
}
