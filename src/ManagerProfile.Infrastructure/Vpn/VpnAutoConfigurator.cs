using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Infrastructure.Vpn;

public sealed class VpnAutoConfigurator : IVpnAutoConfigurator
{
    private readonly IVpnProfileRepository _vpnRepository;
    private readonly ICloudflareWarpProvisioner _warpProvisioner;
    private readonly ISingBoxEngineManager? _singBoxEngineManager;
    private readonly IVpnCheckerService? _vpnChecker;

    public VpnAutoConfigurator(
        IVpnProfileRepository vpnRepository,
        ICloudflareWarpProvisioner warpProvisioner,
        ISingBoxEngineManager? singBoxEngineManager = null,
        IVpnCheckerService? vpnChecker = null)
    {
        ArgumentNullException.ThrowIfNull(vpnRepository);
        ArgumentNullException.ThrowIfNull(warpProvisioner);

        _vpnRepository = vpnRepository;
        _warpProvisioner = warpProvisioner;
        _singBoxEngineManager = singBoxEngineManager;
        _vpnChecker = vpnChecker;
    }

    public async Task<VpnAutoConfigureResult> AutoConfigureForProfileAsync(
        bool preferExistingLive = true,
        bool runLiveCheck = true,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (preferExistingLive)
            {
                var allVpns = await _vpnRepository.GetAllAsync(cancellationToken).ConfigureAwait(false);
                var usage = await _vpnRepository.GetUsageCountsAsync(cancellationToken).ConfigureAwait(false);

                var bestLive = allVpns
                    .Where(v => v.Status == VpnStatus.Live)
                    .OrderBy(v => usage.GetValueOrDefault(v.Id))
                    .ThenBy(v => v.LatencyMs ?? int.MaxValue)
                    .ThenBy(v => v.CreatedAtUtc)
                    .FirstOrDefault();

                if (bestLive is not null)
                {
                    var usedBy = usage.GetValueOrDefault(bestLive.Id);
                    return new VpnAutoConfigureResult(
                        Success: true,
                        VpnProfile: bestLive,
                        CreatedNew: false,
                        SourceSummary: $"Đã chọn từ Kho VPN (Live • {usedBy} hồ sơ đang dùng): {bestLive.Name}",
                        CheckResult: null,
                        ErrorMessage: null);
                }

                // Fallback: recently synced provider entry (not marked Dead) before provisioning a new WARP key.
                var bestSynced = allVpns
                    .Where(v => v.ProviderId.HasValue && v.Status != VpnStatus.Dead)
                    .OrderBy(v => usage.GetValueOrDefault(v.Id))
                    .ThenByDescending(v => v.UpdatedAtUtc)
                    .FirstOrDefault();

                if (bestSynced is not null)
                {
                    var checkResult = runLiveCheck
                        ? await TryQuickCheckAsync(bestSynced.Id, cancellationToken).ConfigureAwait(false)
                        : null;
                    var reloaded = await _vpnRepository.GetByIdAsync(bestSynced.Id, cancellationToken).ConfigureAwait(false) ?? bestSynced;
                    return new VpnAutoConfigureResult(
                        Success: true,
                        VpnProfile: reloaded,
                        CreatedNew: false,
                        SourceSummary: $"Đã chọn từ nhà cung cấp đã đồng bộ: {reloaded.Name}",
                        CheckResult: checkResult,
                        ErrorMessage: null);
                }
            }

            // Provision a fresh Cloudflare WARP profile automatically.
            var provisioned = await _warpProvisioner.ProvisionAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!provisioned.Success || provisioned.VpnProfile is null)
            {
                return new VpnAutoConfigureResult(
                    Success: false,
                    VpnProfile: null,
                    CreatedNew: false,
                    SourceSummary: string.Empty,
                    CheckResult: null,
                    ErrorMessage: provisioned.ErrorMessage ?? "Không thể tự tạo cấu hình Cloudflare WARP.");
            }

            var createdVpn = provisioned.VpnProfile;
            var liveCheck = runLiveCheck
                ? await TryQuickCheckAsync(createdVpn.Id, cancellationToken).ConfigureAwait(false)
                : null;
            if (liveCheck is not null)
            {
                createdVpn = await _vpnRepository.GetByIdAsync(createdVpn.Id, cancellationToken).ConfigureAwait(false) ?? createdVpn;
            }

            var statusSuffix = liveCheck switch
            {
                { IsOnline: true } => $" (Live • {liveCheck.CountryCode ?? "N/A"} • {liveCheck.LatencyMs ?? 0} ms)",
                { IsOnline: false } => " (chưa xác nhận Live)",
                _ => string.Empty,
            };

            return new VpnAutoConfigureResult(
                Success: true,
                VpnProfile: createdVpn,
                CreatedNew: true,
                SourceSummary: $"Đã tự tạo mới qua Cloudflare WARP: {createdVpn.Name}{statusSuffix}",
                CheckResult: liveCheck,
                ErrorMessage: null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new VpnAutoConfigureResult(
                Success: false,
                VpnProfile: null,
                CreatedNew: false,
                SourceSummary: string.Empty,
                CheckResult: null,
                ErrorMessage: $"Tự cấu hình VPN 1 chạm thất bại: {ex.Message}");
        }
    }

    private async Task<VpnCheckResult?> TryQuickCheckAsync(Guid vpnId, CancellationToken cancellationToken)
    {
        if (_vpnChecker is null)
        {
            return null;
        }

        if (_singBoxEngineManager is not null)
        {
            var status = await _singBoxEngineManager.GetStatusAsync(cancellationToken).ConfigureAwait(false);
            if (!status.IsReady)
            {
                return null;
            }
        }

        try
        {
            return await _vpnChecker.CheckVpnAsync(vpnId, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }
}
