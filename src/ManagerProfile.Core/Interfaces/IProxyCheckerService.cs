using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Interfaces;

public interface IProxyCheckerService
{
    Task<ProxyCheckResult> CheckAsync(ProxyServer proxy, CancellationToken cancellationToken = default);
    Task<ProxyCheckResult> CheckAndUpdateAsync(ProxyServer proxy, CancellationToken cancellationToken = default);
}
