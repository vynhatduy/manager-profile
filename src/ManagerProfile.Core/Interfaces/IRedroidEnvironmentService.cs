using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Interfaces;

public interface IRedroidEnvironmentService
{
    Task<bool> NeedsInteractiveSetupAsync(
        RedroidProviderSettings settings,
        CancellationToken cancellationToken = default);

    Task<RedroidSetupResult> EnsureEnvironmentReadyAsync(
        RedroidProviderSettings settings,
        IProgress<RedroidSetupProgress>? progress = null,
        CancellationToken cancellationToken = default,
        string? dataDirectory = null);
}
