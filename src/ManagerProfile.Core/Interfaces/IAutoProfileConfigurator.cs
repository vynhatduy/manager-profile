using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Interfaces;

public interface IAutoProfileConfigurator
{
    Task<Profile> BuildDraftAsync(
        AutoProfileRequest? request = null,
        CancellationToken cancellationToken = default);

    Task<AutoProfileCreationResult> CreateQuickProfilesAsync(
        AutoProfileRequest request,
        CancellationToken cancellationToken = default);
}
