using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;

namespace ManagerProfile.Core.Interfaces;

public interface IBrowserCoreRepository
{
    Task<BrowserCore> CreateAsync(BrowserCore core, CancellationToken cancellationToken = default);
    Task<BrowserCore?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<BrowserCore>> GetAllAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<BrowserCore>> GetByEngineAsync(BrowserEngineType engineType, CancellationToken cancellationToken = default);
    Task<BrowserCore?> GetDefaultAsync(BrowserEngineType engineType, CancellationToken cancellationToken = default);
    Task<bool> UpdateAsync(BrowserCore core, CancellationToken cancellationToken = default);
    Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default);
}
