using ManagerProfile.Core.Entities;

namespace ManagerProfile.Core.Interfaces;

public interface IGroupRepository
{
    Task<ProfileGroup> CreateAsync(ProfileGroup group, CancellationToken cancellationToken = default);
    Task<ProfileGroup?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<ProfileGroup?> GetByNameAsync(string name, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ProfileGroup>> GetAllAsync(CancellationToken cancellationToken = default);
    Task<bool> UpdateAsync(ProfileGroup group, CancellationToken cancellationToken = default);
    Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default);
}
