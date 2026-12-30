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
    private readonly ISingBoxEngineManager? _singBoxEngineManager;

    public VpnCheckerService(
        IVpnTunnelManager tunnelManager,
        IVpnProfileRepository vpnRepository,
        IGeoIpProvider? geoIpProvider = null,
        ProxyCheckerOptions? options = null,
        Func<WebProxy?, HttpMessageHandler>? handlerFactory = null,
        ISingBoxEngineManager? singBoxEngineManager = null)
    {
        ArgumentNullException.ThrowIfNull(tunnelManager);
        ArgumentNullException.ThrowIfNull(vpnRepository);

        _tunnelManager = tunnelManager;
        _vpnRepository = vpnRepository;
        _options = options ?? new ProxyCheckerOptions { Timeout = VpnSafetySettings.DefaultVpnCheckTimeout };
        _geoIpProvider = geoIpProvider ?? new IpWhoIsGeoIpProvider(_options.GeoIpEndpoint);
        _handlerFactory = handlerFactory ?? CreateDefaultHandler;
        _singBoxEngineManager = singBoxEngineManager;
    }

    public Task<VpnCheckResult> CheckTunnelPortAsync(int localPort, CancellationToken cancellationToken = default) =>
        CheckTunnelPortAsync(localPort, "127.0.0.1", cancellationToken);

    public async Task<VpnCheckResult> CheckTunnelPortAsync(
        int localPort,
        string listenAddress,
        CancellationToken cancellationToken = default)
    {
        var checkedAt = DateTimeOffset.UtcNow;
        if (localPort is < 1 or > 65535)
        {
            return new VpnCheckResult(false, null, null, null, null, null, "Cổng VPN cục bộ không hợp lệ.", checkedAt);
        }

        try
        {
            var probeHost = VpnNetworkLabelFormatter.ResolveProbeAddress(listenAddress);
            var proxyUri = probeHost.Contains(':', StringComparison.Ordinal)
                ? $"http://[{probeHost}]:{localPort}"
                : $"http://{probeHost}:{localPort}";
            var webProxy = new WebProxy(proxyUri);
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
        var (result, _) = await CheckVpnProfileCoreAsync(vpnProfile, cancellationToken).ConfigureAwait(false);
        return result;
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

        var (result, isBinaryError) = await CheckVpnProfileCoreAsync(vpnProfile, cancellationToken).ConfigureAwait(false);
        if (isBinaryError)
        {
            // Keep existing status (e.g. Unknown or previous Live) when sing-box itself is missing or failed to download.
            return result;
        }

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

    private async Task<(VpnCheckResult Result, bool IsBinaryError)> CheckVpnProfileCoreAsync(
        VpnProfile vpnProfile,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(vpnProfile);
        var checkedAt = DateTimeOffset.UtcNow;

        if (_singBoxEngineManager is not null)
        {
            try
            {
                var status = await _singBoxEngineManager.GetStatusAsync(cancellationToken).ConfigureAwait(false);
                if (!status.IsReady || string.IsNullOrWhiteSpace(status.BinaryPath))
                {
                    var install = await _singBoxEngineManager
                        .EnsureInstalledAsync(cancellationToken: cancellationToken)
                        .ConfigureAwait(false);
                    if (!install.Success || string.IsNullOrWhiteSpace(install.BinaryPath))
                    {
                        var error = string.IsNullOrWhiteSpace(install.Message)
                            ? $"Không thể tải lõi sing-box v{_singBoxEngineManager.PinnedVersion}."
                            : install.Message;
                        return (CreateFailureResult(error, checkedAt), true);
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                return (CreateFailureResult($"Không thể chuẩn bị lõi sing-box: {ex.Message}", checkedAt), true);
            }
        }

        VpnTunnelSession? session = null;

        try
        {
            session = await _tunnelManager.StartTunnelAsync(vpnProfile, cancellationToken).ConfigureAwait(false);
            var checkResult = await CheckTunnelPortAsync(session.LocalPort, session.ListenAddress, cancellationToken).ConfigureAwait(false);
            return (checkResult, false);
        }
        catch (VpnBinaryMissingException ex)
        {
            return (CreateFailureResult(ex.Message, checkedAt), true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (CreateFailureResult(ex.Message, checkedAt), false);
        }
        finally
        {
            if (session is not null)
            {
                try { await _tunnelManager.StopTunnelAsync(session.TunnelId, CancellationToken.None).ConfigureAwait(false); } catch { }
            }
        }
    }

    private static VpnCheckResult CreateFailureResult(string errorMessage, DateTimeOffset checkedAt) =>
        new(
            IsOnline: false,
            LatencyMs: null,
            ExitIp: null,
            CountryCode: null,
            Timezone: null,
            Locale: null,
            ErrorMessage: errorMessage,
            CheckedAt: checkedAt);

    private static HttpMessageHandler CreateDefaultHandler(WebProxy? webProxy) =>
        new SocketsHttpHandler
        {
            Proxy = webProxy,
            UseProxy = webProxy is not null,
            AllowAutoRedirect = true,
            PooledConnectionLifetime = TimeSpan.FromMinutes(1),
        };
}
