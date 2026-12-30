using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Interfaces;

public sealed record DockerImagePullResult(
    bool Success,
    bool UsedFallbackNeeded = false,
    bool WasCancelled = false,
    string Message = "",
    string? ErrorDetail = null);

public interface IDockerImagePullClient
{
    Task<DockerImagePullResult> PullImageAsync(
        string imageName,
        IProgress<RedroidSetupProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
