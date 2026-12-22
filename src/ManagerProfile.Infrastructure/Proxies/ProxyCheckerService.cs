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

    private static HttpMessageHandler CreateDefaultHandler(WebProxy? webProxy) =>
        new SocketsHttpHandler
        {
            Proxy = webProxy,
            UseProxy = webProxy is not null,
            AllowAutoRedirect = true,
            PooledConnectionLifetime = TimeSpan.FromMinutes(1),
        };
}
