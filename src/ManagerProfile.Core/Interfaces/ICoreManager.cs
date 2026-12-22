using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Interfaces;

public interface ICoreManager
{
    string CoresDirectory { get; }
    Task<IReadOnlyList<BrowserCore>> ListInstalledCoresAsync(CancellationToken cancellationToken = default);
    Task<BrowserCore> InstallCoreAsync(
        CorePackageDescriptor package,
        IProgress<CoreDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default);
    Task<bool> SetDefaultCoreAsync(Guid coreId, CancellationToken cancellationToken = default);
    Task<bool> UninstallCoreAsync(Guid coreId, bool deleteFiles = true, CancellationToken cancellationToken = default);
    Task<bool> VerifyChecksumAsync(string filePath, string expectedSha256, CancellationToken cancellationToken = default);
    Task<int> ReconcileInstalledCoresAsync(CancellationToken cancellationToken = default);
}
