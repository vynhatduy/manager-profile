using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Interfaces;

public interface IBrowserDependencyCatalog
{
    const string CatalogOverrideJsonKey = "dependencies.catalog_override_json";

    string GetCurrentRuntimeId();

    Task<BrowserDependencyEntry?> ResolveAsync(
        BrowserEngineType engineType,
        string? runtimeId = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<BrowserDependencyEntry>> GetAllEntriesAsync(
        string? runtimeId = null,
        CancellationToken cancellationToken = default);
}

public interface IBrowserDependencyService
{
    Task<BrowserDependencyStatus> IsReadyAsync(
        Profile profile,
        CancellationToken cancellationToken = default);

    Task<BrowserDependencyStatus> IsEngineReadyAsync(
        BrowserEngineType engineType,
        Guid? preferredCoreId = null,
        CancellationToken cancellationToken = default);

    Task<BrowserDependencyResult> EnsureReadyAsync(
        Profile profile,
        IProgress<BrowserDependencyProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
