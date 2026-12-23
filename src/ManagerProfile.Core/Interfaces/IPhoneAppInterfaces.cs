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
    Task<string> EnsureApkAvailableAsync(
        PhoneBootstrapAppSelection selection,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default);
}
