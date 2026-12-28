using System.Diagnostics;
using System.Net;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Infrastructure.Proxies;

namespace ManagerProfile.Infrastructure.Vpn;

public sealed class VpnCheckerService : IVpnCheckerService
{
    private readonly IVpnTunnelManager _tunnelManager;
    private readonly IVpnProfileRepository _vpnRepository;
    private readonly IGeoIpProvider _geoIpProvider;
    private readonly ProxyCheckerOptions _options;
    private readonly Func<WebProxy?, HttpMessageHandler> _handlerFactory;

    public VpnCheckerService(
        IVpnTunnelManager tunnelManager,
        IVpnProfileRepository vpnRepository,
        IGeoIpProvider? geoIpProvider = null,
        ProxyCheckerOptions? options = null,
        Func<WebProxy?, HttpMessageHandler>? handlerFactory = null)
    {
        ArgumentNullException.ThrowIfNull(tunnelManager);
        ArgumentNullException.ThrowIfNull(vpnRepository);

        _tunnelManager = tunnelManager;
        _vpnRepository = vpnRepository;
        _options = options ?? new ProxyCheckerOptions();
        _geoIpProvider = geoIpProvider ?? new IpWhoIsGeoIpProvider(_options.GeoIpEndpoint);
        _handlerFactory = handlerFactory ?? CreateDefaultHandler;
    }

    public async Task<VpnCheckResult> CheckTunnelPortAsync(int localPort, CancellationToken cancellationToken = default)
    {
        var checkedAt = DateTimeOffset.UtcNow;
        if (localPort is < 1 or > 65535)
        {
            return new VpnCheckResult(false, null, null, null, null, null, "Cổng VPN cục bộ không hợp lệ.", checkedAt);
        }

        try
        {
            var webProxy = new WebProxy($"http://127.0.0.1:{localPort}");
            using var handler = _handlerFactory(webProxy);
            using var httpClient = new HttpClient(handler, disposeHandler: false)
            {
                Timeout = _options.Timeout,
            };

            var stopwatch = Stopwatch.StartNew();
            var geoInfo = await _geoIpProvider.LookupAsync(httpClient, cancellationToken).ConfigureAwait(false);
            stopwatch.Stop();

            return new VpnCheckResult(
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
            return new VpnCheckResult(
                IsOnline: false,
                LatencyMs: null,
                ExitIp: null,
                CountryCode: null,
                Timezone: null,
                Locale: null,
                ErrorMessage: ex.Message,
                CheckedAt: checkedAt);
        }
    }

    public async Task<VpnCheckResult> CheckVpnProfileAsync(VpnProfile vpnProfile, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(vpnProfile);
        var checkedAt = DateTimeOffset.UtcNow;
        VpnTunnelSession? session = null;

        try
        {
            session = await _tunnelManager.StartTunnelAsync(vpnProfile, cancellationToken).ConfigureAwait(false);
            return await CheckTunnelPortAsync(session.LocalPort, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new VpnCheckResult(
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
                try { await _tunnelManager.StopTunnelAsync(session.TunnelId, CancellationToken.None).ConfigureAwait(false); } catch { }
            }
        }
    }

    public async Task<VpnCheckResult> CheckVpnAsync(Guid vpnProfileId, CancellationToken cancellationToken = default)
    {
        var vpnProfile = await _vpnRepository.GetByIdAsync(vpnProfileId, cancellationToken).ConfigureAwait(false);
        if (vpnProfile is null)
        {
            return new VpnCheckResult(
                IsOnline: false,
                LatencyMs: null,
                ExitIp: null,
                CountryCode: null,
                Timezone: null,
                Locale: null,
                ErrorMessage: $"Không tìm thấy cấu hình VPN '{vpnProfileId}'.",
                CheckedAt: DateTimeOffset.UtcNow);
        }

        var result = await CheckVpnProfileAsync(vpnProfile, cancellationToken).ConfigureAwait(false);
        vpnProfile.Status = result.IsOnline ? VpnStatus.Live : VpnStatus.Dead;
        vpnProfile.LatencyMs = result.LatencyMs;

        if (result.IsOnline)
        {
            vpnProfile.LastCheckedIp = result.ExitIp;
            vpnProfile.CountryCode = result.CountryCode;
            vpnProfile.Timezone = result.Timezone;
            vpnProfile.Locale = result.Locale;
        }

        await _vpnRepository.UpdateAsync(vpnProfile, cancellationToken).ConfigureAwait(false);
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
