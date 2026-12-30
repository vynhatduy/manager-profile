using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using ManagerProfile.Api;
using ManagerProfile.Core.Fingerprint;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Phones;
using ManagerProfile.Core.Vpn;
using ManagerProfile.Infrastructure.Browsers;
using ManagerProfile.Infrastructure.Data;
using ManagerProfile.Infrastructure.Data.Migrations;
using ManagerProfile.Infrastructure.Data.Repositories;
using ManagerProfile.Infrastructure.Launching;
using ManagerProfile.Infrastructure.Phones;
using ManagerProfile.Infrastructure.Proxies;
using ManagerProfile.Infrastructure.Storage;
using ManagerProfile.Infrastructure.Updates;
using ManagerProfile.Infrastructure.Vpn;
using ManagerProfile.Platform.Processes;
using ManagerProfile.Platform.Security;

var config = ParseArguments(args);
if (config.ShowHelp)
{
    PrintHelp();
    return 0;
}

using var shutdownCts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    shutdownCts.Cancel();
};

using var sigTerm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, ctx =>
{
    ctx.Cancel = true;
    shutdownCts.Cancel();
});

var sqliteOptions = new SqliteOptions(config.DbPath);
var connectionFactory = new SqliteConnectionFactory(sqliteOptions);
var migrator = new DatabaseMigrator(connectionFactory);
await migrator.InitializeAsync(shutdownCts.Token).ConfigureAwait(false);

var secretProtector = SecretProtectorFactory.Create();
var profiles = new SqliteProfileRepository(connectionFactory);
var groups = new SqliteGroupRepository(connectionFactory);
var tags = new SqliteTagRepository(connectionFactory);
var proxies = new SqliteProxyRepository(connectionFactory, secretProtector);
var vpnProfiles = new SqliteVpnProfileRepository(connectionFactory, secretProtector);
var vpnProviders = new SqliteVpnProviderRepository(connectionFactory, secretProtector);
var cores = new SqliteBrowserCoreRepository(connectionFactory);
var extensions = new SqliteExtensionRepository(connectionFactory);
var settings = new SqliteAppSettingsRepository(connectionFactory, secretProtector);
var phoneProviders = new SqlitePhoneProviderRepository(connectionFactory);
var phoneProfiles = new SqlitePhoneProfileRepository(connectionFactory);

using var httpClient = new HttpClient();
var configuredCoresDir = !string.IsNullOrWhiteSpace(config.CoresDir)
    ? config.CoresDir
    : await CoreManagerOptions.ResolveConfiguredCoresDirectoryAsync(settings, shutdownCts.Token).ConfigureAwait(false);
var coreManagerOptions = new CoreManagerOptions(configuredCoresDir);
var detector = new BrowserDetector(settings, cores, coreManagerOptions: coreManagerOptions);
var coreManager = new CoreManager(coreManagerOptions, cores, httpClient);
var storagePathProvider = new ProfileStoragePathProvider(config.ProfilesDir);
var storage = new ProfileStorageService(storagePathProvider, profiles, extensions);
var dependencyCatalog = new DefaultBrowserDependencyCatalog(settings);
var dependencyService = new BrowserDependencyService(
    dependencyCatalog,
    coreManager,
    detector,
    cores,
    storage,
    httpClient,
    coreManagerOptions: coreManagerOptions);
var fingerprint = new FingerprintGenerator();
await using var proxyBridge = new LocalProxyBridge();
var proxyChecker = new ProxyCheckerService(proxyBridge, proxies);
var phoneSpecGenerator = new MobileDeviceSpecGenerator();
var phoneAppCatalog = new PhoneAppCatalogService(settings);
using var phoneHttpClient = new HttpClient(new HttpClientHandler
{
    AllowAutoRedirect = true,
    MaxAutomaticRedirections = 10,
})
{
    Timeout = TimeSpan.FromMinutes(10),
};
var phoneAppPackageManager = new PhoneAppPackageManager(storagePathProvider, phoneHttpClient);
var commandRunner = new ProcessCommandRunner();
var scrcpyLauncher = new ScrcpyLauncher(commandRunner);
var simulatedPhoneProvider = new SimulatedPhoneProvider(storagePathProvider);
var redroidPhoneProvider = new RedroidDockerPhoneProvider(
    storagePathProvider,
    commandRunner,
    phoneProviders,
    proxyBridge,
    scrcpyLauncher: scrcpyLauncher);
IPhoneProvider[] phoneProviderAdapters = [simulatedPhoneProvider, redroidPhoneProvider, .. Stage2StubPhoneProvider.CreateAll()];
await using var processManager = ProcessManagerFactory.Create();
var vpnParser = new VpnConfigParser();
var singBoxGenerator = new SingBoxConfigGenerator(vpnParser);
var singBoxEngine = new SingBoxEngineManager(settings, coreManagerOptions, httpClient);
await using var vpnTunnelManager = new SingBoxVpnTunnelManager(
    singBoxEngine,
    singBoxGenerator,
    processManager: processManager);
var vpnChecker = new VpnCheckerService(vpnTunnelManager, vpnProfiles, singBoxEngineManager: singBoxEngine);
var warpProvisioner = new CloudflareWarpProvisioner(httpClient, settings, vpnProfiles, vpnParser);
var vpnSyncService = new VpnProviderSyncService(httpClient, settings, vpnProviders, vpnProfiles, warpProvisioner, vpnParser);
var vpnAutoConfigurator = new VpnAutoConfigurator(vpnProfiles, warpProvisioner, singBoxEngine, vpnChecker);
var phoneManager = new PhoneManagerService(
    phoneProviders,
    phoneProfiles,
    proxies,
    groups,
    tags,
    storagePathProvider,
    phoneSpecGenerator,
    phoneProviderAdapters,
    scrcpyLauncher,
    phoneAppPackageManager,
    vpnProfiles,
    vpnTunnelManager,
    singBoxEngine,
    vpnChecker);
var launcher = new ChromiumLauncher(
    proxyBridge: proxyBridge,
    options: ChromiumLauncherOptions.FromEnvironment(),
    processManager: processManager,
    profileRepository: profiles,
    proxyChecker: proxyChecker,
    settingsRepository: settings,
    proxyRepository: proxies,
    vpnProfileRepository: vpnProfiles,
    vpnTunnelManager: vpnTunnelManager,
    singBoxEngineManager: singBoxEngine,
    vpnChecker: vpnChecker);
await using var launcherScope = launcher;
var cacheCleaner = new ProfileCacheCleanerService(profiles, storage, launcher);
var nodeVersion = Assembly.GetExecutingAssembly()
    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
    ?? Assembly.GetExecutingAssembly().GetName().Version?.ToString(3)
    ?? "1.0.0";
var appUpdater = new GitHubAppUpdateService(httpClient, settings, nodeVersion);

await detector.SyncSystemBrowsersAsync(shutdownCts.Token).ConfigureAwait(false);

var apiOptions = new LocalApiOptions
{
    Host = config.Host,
    Port = config.Port,
    AllowNonLoopbackHost = config.AllowNonLoopback,
    ApiKey = config.ApiKey,
    RequireApiKeyForNonLoopback = true,
    ForceHeadless = config.Headless,
};

await using var apiServer = new LocalApiServer(new LocalApiDependencies
{
    Profiles = profiles,
    Groups = groups,
    Tags = tags,
    Proxies = proxies,
    BrowserCores = cores,
    Extensions = extensions,
    AppSettings = settings,
    ProfileStorage = storage,
    FingerprintGenerator = fingerprint,
    BrowserLauncher = launcher,
    ProxyChecker = proxyChecker,
    VpnProfiles = vpnProfiles,
    VpnProviders = vpnProviders,
    VpnConfigParser = vpnParser,
    VpnChecker = vpnChecker,
    CloudflareWarpProvisioner = warpProvisioner,
    VpnProviderSyncService = vpnSyncService,
    VpnAutoConfigurator = vpnAutoConfigurator,
    CacheCleaner = cacheCleaner,
    BrowserDependencyService = dependencyService,
    PhoneProviders = phoneProviders,
    PhoneProfiles = phoneProfiles,
    PhoneManager = phoneManager,
    MobileDeviceSpecGenerator = phoneSpecGenerator,
    PhoneAppCatalog = phoneAppCatalog,
    AppUpdater = appUpdater,
}, apiOptions);

string url;
try
{
    url = await apiServer.StartAsync(shutdownCts.Token).ConfigureAwait(false);
}
catch (Exception ex)
{
    Console.Error.WriteLine($"[ManagerProfile.Node] Failed to start: {ex.Message}");
    return 1;
}

Console.WriteLine($"[ManagerProfile.Node] Listening on {url} (headless={config.Headless}, apiKey={(string.IsNullOrWhiteSpace(config.ApiKey) ? "disabled" : "enabled")})");
Console.WriteLine($"[ManagerProfile.Node] Database: {sqliteOptions.DatabasePath}");
Console.WriteLine($"[ManagerProfile.Node] Cores dir: {coreManagerOptions.CoresDirectory}");
Console.WriteLine("[ManagerProfile.Node] Press Ctrl+C or send SIGTERM to stop.");

try
{
    await Task.Delay(Timeout.Infinite, shutdownCts.Token).ConfigureAwait(false);
}
catch (OperationCanceledException)
{
    // Graceful shutdown requested.
}

Console.WriteLine("[ManagerProfile.Node] Shutting down...");
await apiServer.StopAsync(CancellationToken.None).ConfigureAwait(false);
await phoneManager.StopAllAsync(CancellationToken.None).ConfigureAwait(false);
await launcher.StopAllAsync(CancellationToken.None).ConfigureAwait(false);
await vpnTunnelManager.StopAllAsync(CancellationToken.None).ConfigureAwait(false);
await processManager.StopAllAsync(cancellationToken: CancellationToken.None).ConfigureAwait(false);
connectionFactory.ClearPools();
return 0;

static NodeConfig ParseArguments(string[] args)
{
    var host = Environment.GetEnvironmentVariable("MP_HOST") ?? LocalApiDefaults.DefaultHost;
    int? port = int.TryParse(Environment.GetEnvironmentVariable("MP_PORT"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var envPort)
        ? envPort
        : LocalApiDefaults.DefaultPort;
    var apiKey = Environment.GetEnvironmentVariable("MP_API_KEY");
    var dbPath = Environment.GetEnvironmentVariable("MP_DB_PATH");
    var profilesDir = Environment.GetEnvironmentVariable("MP_PROFILES_DIR");
    var coresDir = Environment.GetEnvironmentVariable("MP_CORES_DIR");
    var allowNonLoopback = string.Equals(Environment.GetEnvironmentVariable("MP_ALLOW_NON_LOOPBACK"), "true", StringComparison.OrdinalIgnoreCase);
    var headless = !string.Equals(Environment.GetEnvironmentVariable("MP_HEADLESS"), "false", StringComparison.OrdinalIgnoreCase);
    var showHelp = false;

    for (var i = 0; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--help":
            case "-h":
                showHelp = true;
                break;
            case "--host" when i + 1 < args.Length:
                host = args[++i];
                break;
            case "--port" when i + 1 < args.Length && int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var p):
                port = p;
                break;
            case "--api-key" when i + 1 < args.Length:
                apiKey = args[++i];
                break;
            case "--db-path" when i + 1 < args.Length:
                dbPath = args[++i];
                break;
            case "--profiles-dir" when i + 1 < args.Length:
                profilesDir = args[++i];
                break;
            case "--cores-dir" when i + 1 < args.Length:
                coresDir = args[++i];
                break;
            case "--allow-non-loopback":
                allowNonLoopback = true;
                break;
            case "--headless":
                headless = true;
                break;
            case "--no-headless":
                headless = false;
                break;
        }
    }

    return new NodeConfig(host, port, apiKey, dbPath, profilesDir, coresDir, allowNonLoopback, headless, showHelp);
}

static void PrintHelp()
{
    Console.WriteLine("""
        ManagerProfile.Node — Headless Remote Browser Worker Daemon (no GUI/X11)

        Options:
          --host <ip>            Bind IP address (default: 127.0.0.1, or MP_HOST)
          --port <port>          Listen port (default: 19995, or MP_PORT)
          --api-key <secret>     Shared secret required in X-API-Key header (or MP_API_KEY)
          --allow-non-loopback   Allow binding 0.0.0.0 or LAN IP (requires --api-key)
          --db-path <path>       Custom SQLite DB path (or MP_DB_PATH)
          --profiles-dir <path>  Custom profiles user-data-dir root (or MP_PROFILES_DIR)
          --cores-dir <path>     Custom portable cores root (or MP_CORES_DIR)
          --headless             Default browser launches to --headless=new (default: enabled)
          --no-headless          Default browser launches to headed mode
          -h, --help             Show this help message
        """);
}

internal sealed record NodeConfig(
    string Host,
    int? Port,
    string? ApiKey,
    string? DbPath,
    string? ProfilesDir,
    string? CoresDir,
    bool AllowNonLoopback,
    bool Headless,
    bool ShowHelp);
