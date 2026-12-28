using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;

namespace ManagerProfile.Core.Interfaces;

public interface IProfileRepository
{
    Task<Profile> CreateAsync(Profile profile, CancellationToken cancellationToken = default);
    Task<Profile?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Profile>> GetAllAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Profile>> GetByGroupAsync(Guid groupId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Profile>> GetByTagAsync(Guid tagId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Profile>> GetByEngineAsync(BrowserEngineType engineType, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Profile>> GetByStatusAsync(ProfileStatus status, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Profile>> SearchAsync(string query, CancellationToken cancellationToken = default);
    Task<bool> UpdateAsync(Profile profile, CancellationToken cancellationToken = default);
    Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default);
    Task<bool> SoftDeleteAsync(Guid id, DateTime deletedAtUtc, CancellationToken cancellationToken = default);
    Task<bool> RestoreAsync(Guid id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Profile>> GetDeletedAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Profile>> PurgeExpiredTrashAsync(DateTime cutoffUtc, CancellationToken cancellationToken = default);
    Task<bool> HardDeleteAsync(Guid id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Guid>> GetTagIdsAsync(Guid profileId, CancellationToken cancellationToken = default);
    Task SetTagsAsync(Guid profileId, IEnumerable<Guid> tagIds, CancellationToken cancellationToken = default);
    Task AddTagAsync(Guid profileId, Guid tagId, CancellationToken cancellationToken = default);
    Task<bool> RemoveTagAsync(Guid profileId, Guid tagId, CancellationToken cancellationToken = default);
}
