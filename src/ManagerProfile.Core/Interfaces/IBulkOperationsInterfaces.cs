using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Interfaces;

public interface IProfileBulkTransferService
{
    Task<int> ExportToJsonAsync(
        Stream destination,
        IEnumerable<Guid>? profileIds = null,
        bool includeCookies = false,
        CancellationToken cancellationToken = default);

    Task<int> ExportToCsvAsync(
        Stream destination,
        IEnumerable<Guid>? profileIds = null,
        CancellationToken cancellationToken = default);

    Task<ProfileBulkImportResult> ImportFromJsonAsync(
        Stream source,
        CancellationToken cancellationToken = default);

    Task<ProfileBulkImportResult> ImportFromCsvAsync(
        Stream source,
        CancellationToken cancellationToken = default);
}

public interface IProfileCacheCleanerService
{
    Task<CacheCleanResult> CleanProfileAsync(
        Guid profileId,
        CancellationToken cancellationToken = default);

    Task<CacheCleanResult> CleanProfilesAsync(
        IEnumerable<Guid>? profileIds = null,
        CancellationToken cancellationToken = default);
}

public interface IProxyAutoAssignService
{
    Task<ProxyAutoAssignResult> AutoAssignAsync(
        ProxyAutoAssignRequest request,
        CancellationToken cancellationToken = default);
}
