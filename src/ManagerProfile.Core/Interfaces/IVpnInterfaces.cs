using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Interfaces;

public interface IVpnConfigParser
{
    VpnParseResult ParseSingle(string rawConfigOrUri, string? fallbackName = null);
    VpnBulkParseResult ParseBulk(string input, string? fallbackName = null);
}

public interface ISingBoxConfigGenerator
{
    string PinnedVersion { get; }
    string GenerateJson(VpnProfile vpnProfile, int localPort);
    string GenerateJson(ParsedVpnConfig config, int localPort);
}

public interface IVpnProfileRepository
{
    Task<VpnProfile> CreateAsync(VpnProfile vpnProfile, CancellationToken cancellationToken = default);
    Task<VpnProfile?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<VpnProfile>> GetAllAsync(CancellationToken cancellationToken = default);
    Task<bool> UpdateAsync(VpnProfile vpnProfile, CancellationToken cancellationToken = default);
    Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default);
    Task<IReadOnlyDictionary<Guid, int>> GetUsageCountsAsync(CancellationToken cancellationToken = default);
}

public interface ISingBoxEngineManager
{
    string PinnedVersion { get; }
    string GetCurrentRuntimeId();
    Task<VpnBinaryStatus> GetStatusAsync(CancellationToken cancellationToken = default);
    Task<VpnBinaryInstallResult> EnsureInstalledAsync(
        IProgress<VpnBinaryDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default);
}

public interface IVpnProcessStarter
{
    IBrowserProcessHandle Start(
        Guid tunnelId,
        string executablePath,
        IReadOnlyList<string> arguments,
        string? workingDirectory = null);
}

public interface IVpnTunnelManager : IAsyncDisposable
{
    IReadOnlyList<VpnTunnelSession> ActiveTunnels { get; }
    VpnTunnelSession? GetTunnel(Guid tunnelId);
    Task<VpnTunnelSession> StartTunnelAsync(VpnProfile vpnProfile, CancellationToken cancellationToken = default);
    Task<bool> StopTunnelAsync(Guid tunnelId, CancellationToken cancellationToken = default);
    Task StopAllAsync(CancellationToken cancellationToken = default);
}

public interface IVpnCheckerService
{
    Task<VpnCheckResult> CheckTunnelPortAsync(int localPort, CancellationToken cancellationToken = default);
    Task<VpnCheckResult> CheckVpnProfileAsync(VpnProfile vpnProfile, CancellationToken cancellationToken = default);
    Task<VpnCheckResult> CheckVpnAsync(Guid vpnProfileId, CancellationToken cancellationToken = default);
}
