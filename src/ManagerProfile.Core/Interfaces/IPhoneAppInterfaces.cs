using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Interfaces;

public interface IPhoneAppCatalogService
{
    const string CatalogOverrideSettingKey = "phones.app_catalog_override";

    Task<IReadOnlyList<PhoneAppCatalogItem>> GetCatalogAsync(
        CancellationToken cancellationToken = default);
}

public interface IPhoneAppPackageManager
{
    string SharedApkRootDirectory { get; }

    string GetPackageApkDirectory(string packageId);

    string? FindLocalSharedPackage(string packageId, string? preferredVersionName = null);

    Task<string> EnsureApkAvailableAsync(
        PhoneBootstrapAppSelection selection,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default);
}
