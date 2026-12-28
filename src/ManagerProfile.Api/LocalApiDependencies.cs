using ManagerProfile.Core.Interfaces;

namespace ManagerProfile.Api;

public sealed class LocalApiDependencies
{
    public required IProfileRepository Profiles { get; init; }
    public required IGroupRepository Groups { get; init; }
    public required ITagRepository Tags { get; init; }
    public required IProxyRepository Proxies { get; init; }
    public required IBrowserCoreRepository BrowserCores { get; init; }
    public required IExtensionRepository Extensions { get; init; }
    public required IAppSettingsRepository AppSettings { get; init; }
    public required IProfileStorageService ProfileStorage { get; init; }
    public required IFingerprintGenerator FingerprintGenerator { get; init; }
    public required IBrowserLauncher BrowserLauncher { get; init; }
    public IProxyCheckerService? ProxyChecker { get; init; }
    public IVpnProfileRepository? VpnProfiles { get; init; }
    public IVpnProviderRepository? VpnProviders { get; init; }
    public IVpnConfigParser? VpnConfigParser { get; init; }
    public IVpnCheckerService? VpnChecker { get; init; }
    public ICloudflareWarpProvisioner? CloudflareWarpProvisioner { get; init; }
    public IVpnProviderSyncService? VpnProviderSyncService { get; init; }
    public IVpnAutoConfigurator? VpnAutoConfigurator { get; init; }
    public IProfileCacheCleanerService? CacheCleaner { get; init; }
    public IBrowserDependencyService? BrowserDependencyService { get; init; }
    public IPhoneProviderRepository? PhoneProviders { get; init; }
    public IPhoneProfileRepository? PhoneProfiles { get; init; }
    public IPhoneManagerService? PhoneManager { get; init; }
    public IMobileDeviceSpecGenerator? MobileDeviceSpecGenerator { get; init; }
    public IPhoneAppCatalogService? PhoneAppCatalog { get; init; }
    public IAppUpdateService? AppUpdater { get; init; }
}
