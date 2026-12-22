using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Interfaces;

public interface IBrowserDetector
{
    Task<IReadOnlyList<BrowserDetectionResult>> DetectAllAsync(CancellationToken cancellationToken = default);
    Task<BrowserDetectionResult> DetectAsync(BrowserEngineType engineType, CancellationToken cancellationToken = default);
    Task<BrowserDetectionResult> SetManualPathAsync(BrowserEngineType engineType, string executablePath, CancellationToken cancellationToken = default);
    Task ClearManualPathAsync(BrowserEngineType engineType, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<BrowserCore>> SyncSystemBrowsersAsync(CancellationToken cancellationToken = default);
}
