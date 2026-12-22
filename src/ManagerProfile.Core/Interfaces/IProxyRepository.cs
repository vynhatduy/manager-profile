using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;

namespace ManagerProfile.Core.Interfaces;

public interface IProxyRepository
{
    Task<ProxyServer> CreateAsync(ProxyServer proxy, CancellationToken cancellationToken = default);
    Task<ProxyServer?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ProxyServer>> GetAllAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ProxyServer>> GetByStatusAsync(ProxyStatus status, CancellationToken cancellationToken = default);
    Task<bool> UpdateAsync(ProxyServer proxy, CancellationToken cancellationToken = default);
    Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default);
}
