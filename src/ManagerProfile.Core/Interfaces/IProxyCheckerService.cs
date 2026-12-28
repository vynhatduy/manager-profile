using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Interfaces;

public interface IProxyCheckerService
{
    Task<ProxyCheckResult> CheckAsync(ProxyServer proxy, CancellationToken cancellationToken = default);
    Task<ProxyCheckResult> CheckAndUpdateAsync(ProxyServer proxy, CancellationToken cancellationToken = default);

    Task<ProxyRotateResult> RotateIpAsync(Guid proxyId, CancellationToken cancellationToken = default) =>
        Task.FromResult(new ProxyRotateResult(
            Success: false,
            ProxyId: proxyId,
            RotateResponseMessage: null,
            CheckResult: null,
            ErrorMessage: "Rotate IP is not implemented by this proxy checker.",
            RotatedAtUtc: DateTimeOffset.UtcNow));
}
