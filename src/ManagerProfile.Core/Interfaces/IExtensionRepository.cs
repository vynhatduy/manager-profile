using ManagerProfile.Core.Entities;

namespace ManagerProfile.Core.Interfaces;

public interface IExtensionRepository
{
    Task<BrowserExtension> CreateAsync(BrowserExtension extension, CancellationToken cancellationToken = default);
    Task<BrowserExtension?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<BrowserExtension>> GetAllAsync(CancellationToken cancellationToken = default);
    Task<bool> UpdateAsync(BrowserExtension extension, CancellationToken cancellationToken = default);
    Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default);
}
