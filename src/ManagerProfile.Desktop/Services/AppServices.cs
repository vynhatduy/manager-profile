using System.Reflection;
using ManagerProfile.Api;
using ManagerProfile.Core.Fingerprint;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Phones;
using ManagerProfile.Core.Security;
using ManagerProfile.Core.Vpn;
using ManagerProfile.Infrastructure.Automation;
using ManagerProfile.Infrastructure.Browsers;
using ManagerProfile.Infrastructure.CloudSync;
using ManagerProfile.Infrastructure.Data;
using ManagerProfile.Infrastructure.Data.Migrations;
using ManagerProfile.Infrastructure.Data.Repositories;
using ManagerProfile.Infrastructure.Diagnostics;
using ManagerProfile.Infrastructure.Launching;
using ManagerProfile.Infrastructure.Phones;
using ManagerProfile.Infrastructure.Profiles;
using ManagerProfile.Infrastructure.Proxies;
using ManagerProfile.Infrastructure.Storage;
using ManagerProfile.Infrastructure.Updates;
using ManagerProfile.Infrastructure.Vpn;
using ManagerProfile.Platform;
using ManagerProfile.Platform.Processes;
using ManagerProfile.Platform.Security;
using ManagerProfile.Platform.Sync;
using ManagerProfile.Platform.Windows;
using ManagerProfile.Core.Windows;

namespace ManagerProfile.Desktop.Services;

public sealed class AppServices : IAsyncDisposable
{
    public const string ThemeSettingKey = "ui.theme";

    private readonly HttpClient _httpClient;
    private readonly HttpClient _phoneApkHttpClient;
    private readonly HttpClient _redroidSetupHttpClient;
    private readonly DockerEngineImagePullClient _dockerImagePullClient;
    private readonly LocalProxyBridge _proxyBridge;
    private string? _cachedApiKey;
    private int _disposed;

    public AppServices(SqliteOptions? sqliteOptions = null, LocalApiOptions? apiOptions = null)
    {
        SqliteOptions = sqliteOptions ?? new SqliteOptions();
        ConnectionFactory = new SqliteConnectionFactory(SqliteOptions);
        Migrator = new DatabaseMigrator(ConnectionFactory);
        SecretProtector = SecretProtectorFactory.Create();

        Profiles = new SqliteProfileRepository(ConnectionFactory);
        Groups = new SqliteGroupRepository(ConnectionFactory);
        Tags = new SqliteTagRepository(ConnectionFactory);
        Proxies = new SqliteProxyRepository(ConnectionFactory, SecretProtector);
        VpnProfiles = new SqliteVpnProfileRepository(ConnectionFactory, SecretProtector);
        VpnProviders = new SqliteVpnProviderRepository(ConnectionFactory, SecretProtector);
        BrowserCores = new SqliteBrowserCoreRepository(ConnectionFactory);
        Extensions = new SqliteExtensionRepository(ConnectionFactory);
        AppSettings = new SqliteAppSettingsRepository(ConnectionFactory, SecretProtector);
        ScheduledJobs = new SqliteScheduledJobRepository(ConnectionFactory);
        RemoteNodes = new SqliteAppSettingsRemoteNodeRepository(AppSettings, SecretProtector);
        PhoneProviders = new SqlitePhoneProviderRepository(ConnectionFactory);
        PhoneProfiles = new SqlitePhoneProfileRepository(ConnectionFactory);

        _httpClient = new HttpClient();
        CoreManagerOptions = new CoreManagerOptions();
        BrowserDetector = new BrowserDetector(AppSettings, BrowserCores, coreManagerOptions: CoreManagerOptions);
        CoreManager = new CoreManager(CoreManagerOptions, BrowserCores, _httpClient);
        ProfileStorageOptions = new ProfileStorageOptions();
        ProfileStoragePathProvider = new ProfileStoragePathProvider(ProfileStorageOptions.ProfilesRootDirectory);
        ProfileStorage = new ProfileStorageService(ProfileStoragePathProvider, Profiles, Extensions);
        BrowserDependencyCatalog = new DefaultBrowserDependencyCatalog(AppSettings);
        BrowserDependencyService = new BrowserDependencyService(
            BrowserDependencyCatalog,
            CoreManager,
            BrowserDetector,
            BrowserCores,
            ProfileStorage,
            _httpClient,
            coreManagerOptions: CoreManagerOptions);
        FingerprintGenerator = new FingerprintGenerator();
        AutoProfileConfigurator = new AutoProfileConfigurator(
            Profiles,
            Proxies,
            BrowserCores,
            ProfileStorage,
            FingerprintGenerator,
            browserDetector: BrowserDetector);
        WindowLayoutCalculator = new WindowLayoutCalculator();
        WindowManager = WindowManagerFactory.Create(WindowLayoutCalculator);

        _proxyBridge = new LocalProxyBridge();
        ProxyChecker = new ProxyCheckerService(_proxyBridge, Proxies);
        ProcessManager = ProcessManagerFactory.Create();
        VpnConfigParser = new VpnConfigParser();
        SingBoxConfigGenerator = new SingBoxConfigGenerator(VpnConfigParser);
        SingBoxEngineManager = new SingBoxEngineManager(AppSettings, CoreManagerOptions, _httpClient);
        VpnTunnelManager = new SingBoxVpnTunnelManager(
            SingBoxEngineManager,
            SingBoxConfigGenerator,
            processManager: ProcessManager);
        VpnChecker = new VpnCheckerService(VpnTunnelManager, VpnProfiles, singBoxEngineManager: SingBoxEngineManager);
        CloudflareWarpProvisioner = new CloudflareWarpProvisioner(_httpClient, AppSettings, VpnProfiles, VpnConfigParser);
        VpnProviderSyncService = new VpnProviderSyncService(_httpClient, AppSettings, VpnProviders, VpnProfiles, CloudflareWarpProvisioner, VpnConfigParser);
        VpnAutoConfigurator = new VpnAutoConfigurator(VpnProfiles, CloudflareWarpProvisioner, SingBoxEngineManager, VpnChecker);
        BrowserLauncher = new ChromiumLauncher(
            proxyBridge: _proxyBridge,
            options: ChromiumLauncherOptions.FromEnvironment(),
            processManager: ProcessManager,
            profileRepository: Profiles,
            proxyChecker: ProxyChecker,
            settingsRepository: AppSettings,
            proxyRepository: Proxies,
            vpnProfileRepository: VpnProfiles,
            vpnTunnelManager: VpnTunnelManager,
            singBoxEngineManager: SingBoxEngineManager,
            vpnChecker: VpnChecker);
        WindowSynchronizer = WindowSynchronizerFactory.Create(BrowserLauncher);
        ProfileArchive = new ProfileArchiveService();
        CloudStorageFactory = new CloudStorageProviderFactory(_httpClient);
        CloudSync = new CloudSyncService(
            AppSettings,
            Profiles,
            ProfileStorage,
            ProfileArchive,
            CloudStorageFactory,
            BrowserLauncher);
        BulkTransfer = new ProfileBulkTransferService(
            Profiles,
            Groups,
            Tags,
            Proxies,
            ProfileStorage,
            FingerprintGenerator,
            BrowserCores);
        CacheCleaner = new ProfileCacheCleanerService(Profiles, ProfileStorage, BrowserLauncher);
        ProxyAutoAssign = new ProxyAutoAssignService(Profiles, Proxies);

        MobileDeviceSpecGenerator = new MobileDeviceSpecGenerator();
        PhoneAppCatalog = new PhoneAppCatalogService(AppSettings);
        _phoneApkHttpClient = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 10,
        })
        {
            Timeout = TimeSpan.FromMinutes(10),
        };
        _redroidSetupHttpClient = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 10,
        })
        {
            Timeout = TimeSpan.FromMinutes(20),
        };
        PhoneAppPackageManager = new PhoneAppPackageManager(ProfileStoragePathProvider, _phoneApkHttpClient);
        var commandRunner = new ProcessCommandRunner();
        _dockerImagePullClient = new DockerEngineImagePullClient();
        RedroidEnvironmentService = new RedroidEnvironmentSetupService(
            commandRunner,
            _redroidSetupHttpClient,
            ProfileStoragePathProvider,
            imagePullClient: _dockerImagePullClient);
        ScrcpyLauncher = new ScrcpyLauncher(commandRunner);
        var simulatedPhoneProvider = new SimulatedPhoneProvider(ProfileStoragePathProvider);
        var redroidPhoneProvider = new RedroidDockerPhoneProvider(
            ProfileStoragePathProvider,
            commandRunner,
            PhoneProviders,
            _proxyBridge,
            scrcpyLauncher: ScrcpyLauncher);
        RedroidProvider = redroidPhoneProvider;
        IPhoneProvider[] phoneProviders = [simulatedPhoneProvider, redroidPhoneProvider, .. Stage2StubPhoneProvider.CreateAll()];
        PhoneManager = new PhoneManagerService(
            PhoneProviders,
            PhoneProfiles,
            Proxies,
            Groups,
            Tags,
            ProfileStoragePathProvider,
            MobileDeviceSpecGenerator,
            phoneProviders,
            ScrcpyLauncher,
            PhoneAppPackageManager,
            VpnProfiles,
            VpnTunnelManager,
            SingBoxEngineManager,
            VpnChecker);

        var desktopVersion = typeof(AppServices).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(AppServices).Assembly.GetName().Version?.ToString(3)
            ?? "1.0.0";
        AppUpdater = new GitHubAppUpdateService(_httpClient, AppSettings, desktopVersion);

        LocalApiServer = new LocalApiServer(new LocalApiDependencies
        {
            Profiles = Profiles,
            Groups = Groups,
            Tags = Tags,
            Proxies = Proxies,
            BrowserCores = BrowserCores,
            Extensions = Extensions,
            AppSettings = AppSettings,
            ProfileStorage = ProfileStorage,
            FingerprintGenerator = FingerprintGenerator,
            BrowserLauncher = BrowserLauncher,
            ProxyChecker = ProxyChecker,
            VpnProfiles = VpnProfiles,
            VpnProviders = VpnProviders,
            VpnConfigParser = VpnConfigParser,
            VpnChecker = VpnChecker,
            CloudflareWarpProvisioner = CloudflareWarpProvisioner,
            VpnProviderSyncService = VpnProviderSyncService,
            VpnAutoConfigurator = VpnAutoConfigurator,
            CacheCleaner = CacheCleaner,
            BrowserDependencyService = BrowserDependencyService,
            PhoneProviders = PhoneProviders,
            PhoneProfiles = PhoneProfiles,
            PhoneManager = PhoneManager,
            MobileDeviceSpecGenerator = MobileDeviceSpecGenerator,
            PhoneAppCatalog = PhoneAppCatalog,
            AppUpdater = AppUpdater,
        }, apiOptions);

        AutomationScheduler = new AutomationSchedulerService(
            ScheduledJobs,
            Profiles,
            () => LocalApiServer.ListeningUrl);
        BatchAutomationRunner = new BatchAutomationRunner(
            Profiles,
            BrowserLauncher,
            BrowserCores,
            Proxies,
            BrowserDependencyService,
            apiUrlProvider: () => LocalApiServer.ListeningUrl,
            apiKeyProvider: () => Volatile.Read(ref _cachedApiKey));
        Diagnostics = new DiagnosticsService(
            Profiles,
            ProfileStorage,
            BrowserLauncher,
            CrashLogger.GetLogFilePath());
        RemoteNodeClient = new RemoteNodeClient(_httpClient);
    }

    public SqliteOptions SqliteOptions { get; }
    public SqliteConnectionFactory ConnectionFactory { get; }
    public DatabaseMigrator Migrator { get; }
    public ISecretProtector SecretProtector { get; }

    public IProfileRepository Profiles { get; }
    public IGroupRepository Groups { get; }
    public ITagRepository Tags { get; }
    public IProxyRepository Proxies { get; }
    public IVpnProfileRepository VpnProfiles { get; }
    public IVpnProviderRepository VpnProviders { get; }
    public IVpnConfigParser VpnConfigParser { get; }
    public ISingBoxConfigGenerator SingBoxConfigGenerator { get; }
    public ISingBoxEngineManager SingBoxEngineManager { get; }
    public IVpnTunnelManager VpnTunnelManager { get; }
    public IVpnCheckerService VpnChecker { get; }
    public ICloudflareWarpProvisioner CloudflareWarpProvisioner { get; }
    public IVpnProviderSyncService VpnProviderSyncService { get; }
    public IVpnAutoConfigurator VpnAutoConfigurator { get; }
    public IBrowserCoreRepository BrowserCores { get; }
    public IExtensionRepository Extensions { get; }
    public IAppSettingsRepository AppSettings { get; }
    public IScheduledJobRepository ScheduledJobs { get; }
    public IRemoteNodeRepository RemoteNodes { get; }
    public IAutomationSchedulerService AutomationScheduler { get; }
    public IBatchAutomationRunner BatchAutomationRunner { get; }
    public IDiagnosticsService Diagnostics { get; }
    public IAppUpdateService AppUpdater { get; }
    public IRemoteNodeClient RemoteNodeClient { get; }

    public IBrowserDetector BrowserDetector { get; }
    public CoreManagerOptions CoreManagerOptions { get; }
    public ICoreManager CoreManager { get; }
    public ProfileStorageOptions ProfileStorageOptions { get; }
    public IProfileStoragePathProvider ProfileStoragePathProvider { get; }
    public IProfileStorageService ProfileStorage { get; }
    public IBrowserDependencyCatalog BrowserDependencyCatalog { get; }
    public IBrowserDependencyService BrowserDependencyService { get; }
    public IFingerprintGenerator FingerprintGenerator { get; }
    public IAutoProfileConfigurator AutoProfileConfigurator { get; }
    public IWindowLayoutCalculator WindowLayoutCalculator { get; }
    public IWindowManager WindowManager { get; }
    public ILocalProxyBridge ProxyBridge => _proxyBridge;
    public IProxyCheckerService ProxyChecker { get; }
    public IProcessManager ProcessManager { get; }
    public IBrowserLauncher BrowserLauncher { get; }
    public IWindowSynchronizer WindowSynchronizer { get; }
    public IProfileArchiveService ProfileArchive { get; }
    public ICloudStorageProviderFactory CloudStorageFactory { get; }
    public ICloudSyncService CloudSync { get; }
    public IProfileBulkTransferService BulkTransfer { get; }
    public IProfileCacheCleanerService CacheCleaner { get; }
    public IProxyAutoAssignService ProxyAutoAssign { get; }
    public IPhoneProviderRepository PhoneProviders { get; }
    public IPhoneProfileRepository PhoneProfiles { get; }
    public IMobileDeviceSpecGenerator MobileDeviceSpecGenerator { get; }
    public IPhoneAppCatalogService PhoneAppCatalog { get; }
    public IPhoneAppPackageManager PhoneAppPackageManager { get; }
    public IScrcpyLauncher ScrcpyLauncher { get; }
    public IRedroidEnvironmentService RedroidEnvironmentService { get; }
    public RedroidDockerPhoneProvider RedroidProvider { get; }
    public IPhoneManagerService PhoneManager { get; }
    public ILocalApiServer LocalApiServer { get; }

    public string PlatformName => PlatformInfo.CurrentOsName;

    public void UpdateCachedApiKey(string? apiKey) =>
        Volatile.Write(ref _cachedApiKey, string.IsNullOrWhiteSpace(apiKey) ? null : apiKey.Trim());

    public async Task<(int SchemaVersion, bool IsDarkTheme, string? ApiError)> InitializeAsync(CancellationToken cancellationToken = default)
    {
        await Migrator.InitializeAsync(cancellationToken).ConfigureAwait(false);
        var schemaVersion = await Migrator.GetCurrentSchemaVersionAsync(cancellationToken).ConfigureAwait(false);
        var savedTheme = await AppSettings.GetAsync(ThemeSettingKey, cancellationToken).ConfigureAwait(false);
        // Light is the default; only an explicitly saved "Dark" choice enables dark mode.
        var isDarkTheme = string.Equals(savedTheme, "Dark", StringComparison.OrdinalIgnoreCase);

        // Apply previously configured profiles root immediately if valid.
        var (rootConfigured, configuredPath, _) = await ManagerProfile.Infrastructure.Storage.ProfileStoragePathProvider
            .LoadAndCheckConfiguredAsync(AppSettings, cancellationToken)
            .ConfigureAwait(false);
        if (rootConfigured && !string.IsNullOrWhiteSpace(configuredPath))
        {
            ProfileStoragePathProvider.UpdateProfilesRoot(configuredPath);
        }

        // Apply previously configured browser cores directory if set.
        var configuredCoresDir = await CoreManagerOptions
            .ResolveConfiguredCoresDirectoryAsync(AppSettings, cancellationToken)
            .ConfigureAwait(false);
        CoreManagerOptions.UpdateCoresDirectory(configuredCoresDir);

        var storedApiKey = await AppSettings.GetAsync(LocalApiOptions.ApiKeySettingKey, cancellationToken).ConfigureAwait(false);
        UpdateCachedApiKey(storedApiKey);

        // Gently purge expired profiles from Trash (if trash.retention_days > 0) after profiles root is resolved.
        try
        {
            var retentionRaw = await AppSettings.GetAsync(TrashSettings.RetentionDaysSettingKey, cancellationToken).ConfigureAwait(false);
            var retentionDays = TrashSettings.ParseRetentionDays(retentionRaw);
            if (retentionDays > 0)
            {
                var cutoffUtc = DateTime.UtcNow.AddDays(-retentionDays);
                var expiredProfiles = await Profiles.PurgeExpiredTrashAsync(cutoffUtc, cancellationToken).ConfigureAwait(false);
                foreach (var expired in expiredProfiles)
                {
                    try
                    {
                        await ProfileStorage.DeleteUserDataDirectoryAsync(expired.Id, expired.BrowserEngine, cancellationToken)
                            .ConfigureAwait(false);
                    }
                    catch
                    {
                        // Ignore individual directory deletion errors on startup.
                    }
                }
            }
        }
        catch
        {
            // Non-fatal on startup; expired trash cleanup retries on next launch.
        }

        // Reconcile and auto-discover extracted portable cores inside storage.cores_dir on startup.
        try
        {
            await CoreManager.ReconcileInstalledCoresAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Non-fatal on startup; cores are re-checked before first profile launch.
        }

        // Ensure system browser entries are synced in SQLite before first profile creation.
        try
        {
            var existingCores = await BrowserCores.GetAllAsync(cancellationToken).ConfigureAwait(false);
            var missingAnySystemEngine = ManagerProfile.Infrastructure.Browsers.BrowserDetector.SystemEngines.Any(engine =>
                !existingCores.Any(c => c.EngineType == engine && c.IsInstalled));
            if (missingAnySystemEngine || !existingCores.Any(c => c.IsSystemBrowser && c.IsInstalled))
            {
                await BrowserDetector.SyncSystemBrowsersAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
            // Non-fatal on startup; system browsers are re-scanned before first launch.
        }

        string? apiError = null;
        try
        {
            await LocalApiServer.StartAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            apiError = ex.Message;
        }

        AutomationScheduler.Start();
        return (schemaVersion, isDarkTheme, apiError);
    }

    public async Task ShutdownAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try { await AutomationScheduler.StopAsync(cancellationToken).ConfigureAwait(false); } catch { }
        try { await LocalApiServer.StopAsync(cancellationToken).ConfigureAwait(false); } catch { }
        try { await WindowSynchronizer.StopAsync(cancellationToken).ConfigureAwait(false); } catch { }
        try { await CloudSync.ReleaseOwnedLocksAsync(cancellationToken).ConfigureAwait(false); } catch { }
        try { await BrowserLauncher.StopAllAsync(cancellationToken).ConfigureAwait(false); } catch { }
        try { await VpnTunnelManager.StopAllAsync(cancellationToken).ConfigureAwait(false); } catch { }
        try { await PhoneManager.StopAllAsync(cancellationToken).ConfigureAwait(false); } catch { }
        try { await ProcessManager.StopAllAsync(cancellationToken: cancellationToken).ConfigureAwait(false); } catch { }

        try { await AutomationScheduler.DisposeAsync().ConfigureAwait(false); } catch { }
        try { await LocalApiServer.DisposeAsync().ConfigureAwait(false); } catch { }
        try { await WindowSynchronizer.DisposeAsync().ConfigureAwait(false); } catch { }
        try { await CloudSync.DisposeAsync().ConfigureAwait(false); } catch { }
        try { await BrowserLauncher.DisposeAsync().ConfigureAwait(false); } catch { }
        try { await VpnTunnelManager.DisposeAsync().ConfigureAwait(false); } catch { }
        try { await ProcessManager.DisposeAsync().ConfigureAwait(false); } catch { }
        try { await _proxyBridge.DisposeAsync().ConfigureAwait(false); } catch { }

        _httpClient.Dispose();
        _phoneApkHttpClient.Dispose();
        _redroidSetupHttpClient.Dispose();
        _dockerImagePullClient.Dispose();
        ConnectionFactory.ClearPools();
    }

    public ValueTask DisposeAsync() => new(ShutdownAsync(CancellationToken.None));
}
