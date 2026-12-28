using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Fingerprint;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Launching;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Proxies;

namespace ManagerProfile.Infrastructure.Profiles;

public sealed class AutoProfileConfigurator : IAutoProfileConfigurator
{
    private readonly IProfileRepository _profileRepository;
    private readonly IProxyRepository _proxyRepository;
    private readonly IBrowserCoreRepository _coreRepository;
    private readonly IProfileStorageService _profileStorage;
    private readonly IFingerprintGenerator _fingerprintGenerator;
    private readonly Func<string, bool> _fileExists;

    public AutoProfileConfigurator(
        IProfileRepository profileRepository,
        IProxyRepository proxyRepository,
        IBrowserCoreRepository coreRepository,
        IProfileStorageService profileStorage,
        IFingerprintGenerator fingerprintGenerator,
        IBrowserDetector? browserDetector = null,
        Func<string, bool>? fileExists = null)
    {
        ArgumentNullException.ThrowIfNull(profileRepository);
        ArgumentNullException.ThrowIfNull(proxyRepository);
        ArgumentNullException.ThrowIfNull(coreRepository);
        ArgumentNullException.ThrowIfNull(profileStorage);
        ArgumentNullException.ThrowIfNull(fingerprintGenerator);

        _profileRepository = profileRepository;
        _proxyRepository = proxyRepository;
        _coreRepository = coreRepository;
        _profileStorage = profileStorage;
        _fingerprintGenerator = fingerprintGenerator;
        _ = browserDetector;
        _fileExists = fileExists ?? File.Exists;
    }

    public async Task<Profile> BuildDraftAsync(
        AutoProfileRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        var req = request ?? new AutoProfileRequest();
        var (engine, core) = await EnsureAndSelectCoreAsync(req.PreferredEngine, cancellationToken).ConfigureAwait(false);
        var existingProfiles = await _profileRepository.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var proxies = await _proxyRepository.GetAllAsync(cancellationToken).ConfigureAwait(false);

        var targetOs = AutoProfileEngineSelector.SelectHostFriendlyOs(req.TargetOs);
        var name = string.IsNullOrWhiteSpace(req.NamePrefix)
            ? Guid.NewGuid().ToString()
            : AutoProfileNameHelper.NextNames(existingProfiles.Select(p => p.Name), req.NamePrefix, 1)[0];

        ProxyServer? assignedProxy = null;
        if (req.ProxyMode == AutoProfileProxyMode.BalancedLiveProxies)
        {
            var usage = BuildUsageMap(existingProfiles);
            assignedProxy = PickLeastUsedLiveProxy(proxies, usage);
        }

        var profileId = Guid.NewGuid();
        var seed = GenerateSeed();
        var locale = assignedProxy is not null
            ? TimezoneLocaleHelper.FirstNonEmptyNonAuto(assignedProxy.Locale, CountryToLocaleMapper.Resolve(assignedProxy.CountryCode))
            : null;
        var timezone = assignedProxy is not null
            ? TimezoneLocaleHelper.FirstNonEmptyNonAuto(assignedProxy.Timezone)
            : null;

        var fp = _fingerprintGenerator.Generate(new FingerprintGenerationOptions(
            Seed: seed,
            TargetOs: targetOs,
            EngineType: engine,
            BrowserVersion: core?.Version,
            Timezone: timezone,
            Locale: locale));

        return new Profile
        {
            Id = profileId,
            Name = name,
            GroupId = req.GroupId,
            NetworkMode = assignedProxy is not null ? ProfileNetworkMode.Proxy : ProfileNetworkMode.Direct,
            ProxyId = assignedProxy?.Id,
            BrowserCoreId = core?.Id,
            BrowserEngine = engine,
            UserDataDir = _profileStorage.GetUserDataDirectory(profileId, engine),
            FingerprintSeed = seed,
            FingerprintJson = fp.ToJson(),
            ResourceLimitJson = new ResourceLimitConfig().ToJson(),
            ExtensionIdsJson = "[]",
            StartupUrl = string.IsNullOrWhiteSpace(req.StartupUrl) ? null : req.StartupUrl.Trim(),
            StartupUrlsJson = string.IsNullOrWhiteSpace(req.StartupUrl) ? "[]" : StartupUrlsHelper.Serialize([req.StartupUrl.Trim()]),
            Notes = string.IsNullOrWhiteSpace(req.Notes) ? null : req.Notes.Trim(),
            Status = ProfileStatus.Stopped,
        };
    }

    public async Task<AutoProfileCreationResult> CreateQuickProfilesAsync(
        AutoProfileRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Count < AutoProfileRequest.MinBatchCount || request.Count > AutoProfileRequest.MaxBatchCount)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                request.Count,
                $"Batch count must be between {AutoProfileRequest.MinBatchCount} and {AutoProfileRequest.MaxBatchCount}.");
        }

        var (engine, core) = await EnsureAndSelectCoreAsync(request.PreferredEngine, cancellationToken).ConfigureAwait(false);
        var existingProfiles = await _profileRepository.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var allProxies = await _proxyRepository.GetAllAsync(cancellationToken).ConfigureAwait(false);

        var targetOs = AutoProfileEngineSelector.SelectHostFriendlyOs(request.TargetOs);
        var names = string.IsNullOrWhiteSpace(request.NamePrefix)
            ? Enumerable.Range(0, request.Count).Select(_ => Guid.NewGuid().ToString()).ToList()
            : AutoProfileNameHelper.NextNames(existingProfiles.Select(p => p.Name), request.NamePrefix, request.Count);

        var usage = BuildUsageMap(existingProfiles);
        var created = new List<Profile>(request.Count);
        var assignedProxyCount = 0;

        foreach (var name in names)
        {
            cancellationToken.ThrowIfCancellationRequested();

            ProxyServer? proxy = null;
            if (request.ProxyMode == AutoProfileProxyMode.BalancedLiveProxies)
            {
                proxy = PickLeastUsedLiveProxy(allProxies, usage);
                if (proxy is not null)
                {
                    usage[proxy.Id] = usage.TryGetValue(proxy.Id, out var current) ? current + 1 : 1;
                    assignedProxyCount++;
                }
            }

            var profileId = Guid.NewGuid();
            var seed = GenerateSeed();
            var locale = proxy is not null
                ? TimezoneLocaleHelper.FirstNonEmptyNonAuto(proxy.Locale, CountryToLocaleMapper.Resolve(proxy.CountryCode))
                : null;
            var timezone = proxy is not null
                ? TimezoneLocaleHelper.FirstNonEmptyNonAuto(proxy.Timezone)
                : null;

            var fp = _fingerprintGenerator.Generate(new FingerprintGenerationOptions(
                Seed: seed,
                TargetOs: targetOs,
                EngineType: engine,
                BrowserVersion: core?.Version,
                Timezone: timezone,
                Locale: locale));

            var userDataDir = await _profileStorage.CreateUserDataDirectoryAsync(profileId, engine, cancellationToken)
                .ConfigureAwait(false);

            var profile = new Profile
            {
                Id = profileId,
                Name = name,
                GroupId = request.GroupId,
                NetworkMode = proxy is not null ? ProfileNetworkMode.Proxy : ProfileNetworkMode.Direct,
                ProxyId = proxy?.Id,
                BrowserCoreId = core?.Id,
                BrowserEngine = engine,
                UserDataDir = userDataDir,
                FingerprintSeed = seed,
                FingerprintJson = fp.ToJson(),
                ResourceLimitJson = new ResourceLimitConfig().ToJson(),
                ExtensionIdsJson = "[]",
                StartupUrl = string.IsNullOrWhiteSpace(request.StartupUrl) ? null : request.StartupUrl.Trim(),
                StartupUrlsJson = string.IsNullOrWhiteSpace(request.StartupUrl) ? "[]" : StartupUrlsHelper.Serialize([request.StartupUrl.Trim()]),
                Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim(),
                Status = ProfileStatus.Stopped,
            };

            try
            {
                var persisted = await _profileRepository.CreateAsync(profile, cancellationToken).ConfigureAwait(false);
                created.Add(persisted);
            }
            catch
            {
                try { await _profileStorage.DeleteUserDataDirectoryAsync(profileId, engine, CancellationToken.None).ConfigureAwait(false); } catch { }
                throw;
            }
        }

        var summary = created.Count == 1
            ? $"Đã tạo nhanh '{created[0].Name}' ({engine}, {(assignedProxyCount > 0 ? "đã gán Proxy Live" : "Direct")})."
            : $"Đã tạo nhanh {created.Count} profile ({engine}, {assignedProxyCount}/{created.Count} gắn Proxy Live).";

        return new AutoProfileCreationResult(created, engine, assignedProxyCount, summary);
    }

    private async Task<(BrowserEngineType Engine, BrowserCore? Core)> EnsureAndSelectCoreAsync(
        BrowserEngineType? preferredEngine,
        CancellationToken cancellationToken)
    {
        var cores = await _coreRepository.GetAllAsync(cancellationToken).ConfigureAwait(false);

        if (preferredEngine.HasValue && Enum.IsDefined(preferredEngine.Value))
        {
            var preferredCore = AutoProfileEngineSelector.SelectCoreForEngine(cores, preferredEngine.Value, _fileExists);
            return (preferredEngine.Value, preferredCore);
        }

        if (AutoProfileEngineSelector.TrySelectBestAvailableCore(cores, preferred: null, _fileExists, out var selectedCore) &&
            selectedCore is not null)
        {
            return (selectedCore.EngineType, selectedCore);
        }

        // Fallback immediately to PortableChromium without blocking profile creation;
        // dependency checks and downloads run lazily on Start.
        return (BrowserEngineType.PortableChromium, null);
    }

    private static Dictionary<Guid, int> BuildUsageMap(IReadOnlyList<Profile> existingProfiles)
    {
        var usage = new Dictionary<Guid, int>();
        foreach (var profile in existingProfiles)
        {
            if (profile.ProxyId.HasValue)
            {
                var id = profile.ProxyId.Value;
                usage[id] = usage.TryGetValue(id, out var c) ? c + 1 : 1;
            }
        }

        return usage;
    }

    private static ProxyServer? PickLeastUsedLiveProxy(
        IReadOnlyList<ProxyServer> proxies,
        IReadOnlyDictionary<Guid, int> usage)
    {
        return proxies
            .Where(p => p.Status == ProxyStatus.Online && p.ProxyType != ProxyType.Direct)
            .OrderBy(p => usage.TryGetValue(p.Id, out var count) ? count : 0)
            .ThenBy(p => p.LatencyMs ?? int.MaxValue)
            .ThenBy(p => p.CreatedAt)
            .FirstOrDefault();
    }

    private static string GenerateSeed() => Guid.NewGuid().ToString("N")[..12];
}
