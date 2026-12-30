using System.Collections.Concurrent;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Fingerprint;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Proxies;

namespace ManagerProfile.Infrastructure.Phones;

public sealed class PhoneManagerService : IPhoneManagerService
{
    private readonly IPhoneProviderRepository _providerRepository;
    private readonly IPhoneProfileRepository _phoneRepository;
    private readonly IProxyRepository _proxyRepository;
    private readonly IGroupRepository _groupRepository;
    private readonly ITagRepository _tagRepository;
    private readonly IProfileStoragePathProvider _storagePathProvider;
    private readonly IMobileDeviceSpecGenerator _specGenerator;
    private readonly IScrcpyLauncher? _scrcpyLauncher;
    private readonly IPhoneAppPackageManager? _appPackageManager;
    private readonly IVpnProfileRepository? _vpnProfileRepository;
    private readonly IVpnTunnelManager? _vpnTunnelManager;
    private readonly ISingBoxEngineManager? _singBoxEngineManager;
    private readonly IVpnCheckerService? _vpnChecker;
    private readonly Func<string> _dockerBridgeAddressResolver;
    private readonly Dictionary<PhoneProviderType, IPhoneProvider> _providers;
    private readonly ConcurrentDictionary<Guid, (PhoneProviderType ProviderType, PhoneRuntimeSession Session)> _activeSessions = new();
    private readonly ConcurrentDictionary<Guid, VpnTunnelSession> _activeVpnTunnels = new();
    private readonly ConcurrentDictionary<Guid, PhoneBootstrapInstallSummary> _lastBootstrapSummaries = new();

    public PhoneManagerService(
        IPhoneProviderRepository providerRepository,
        IPhoneProfileRepository phoneRepository,
        IProxyRepository proxyRepository,
        IGroupRepository groupRepository,
        ITagRepository tagRepository,
        IProfileStoragePathProvider storagePathProvider,
        IMobileDeviceSpecGenerator specGenerator,
        IEnumerable<IPhoneProvider> providers,
        IScrcpyLauncher? scrcpyLauncher = null,
        IPhoneAppPackageManager? appPackageManager = null,
        IVpnProfileRepository? vpnProfileRepository = null,
        IVpnTunnelManager? vpnTunnelManager = null,
        ISingBoxEngineManager? singBoxEngineManager = null,
        IVpnCheckerService? vpnChecker = null,
        Func<string>? dockerBridgeAddressResolver = null)
    {
        ArgumentNullException.ThrowIfNull(providerRepository);
        ArgumentNullException.ThrowIfNull(phoneRepository);
        ArgumentNullException.ThrowIfNull(proxyRepository);
        ArgumentNullException.ThrowIfNull(groupRepository);
        ArgumentNullException.ThrowIfNull(tagRepository);
        ArgumentNullException.ThrowIfNull(storagePathProvider);
        ArgumentNullException.ThrowIfNull(specGenerator);
        ArgumentNullException.ThrowIfNull(providers);

        _providerRepository = providerRepository;
        _phoneRepository = phoneRepository;
        _proxyRepository = proxyRepository;
        _groupRepository = groupRepository;
        _tagRepository = tagRepository;
        _storagePathProvider = storagePathProvider;
        _specGenerator = specGenerator;
        _scrcpyLauncher = scrcpyLauncher;
        _appPackageManager = appPackageManager;
        _vpnProfileRepository = vpnProfileRepository;
        _vpnTunnelManager = vpnTunnelManager;
        _singBoxEngineManager = singBoxEngineManager;
        _vpnChecker = vpnChecker;
        _dockerBridgeAddressResolver = dockerBridgeAddressResolver ?? DefaultResolveDockerBridgeListenAddress;
        _providers = providers.ToDictionary(p => p.ProviderType);
    }

    public event EventHandler<PhoneBootstrapProgressEventArgs>? BootstrapProgressChanged;

    public async Task<IReadOnlyList<(PhoneProviderConfig Config, PhoneProviderCapabilities Capabilities)>> GetProvidersAsync(
        CancellationToken cancellationToken = default)
    {
        var configs = await _providerRepository.GetAllAsync(cancellationToken).ConfigureAwait(false);
        return configs
            .Select(c =>
            {
                var caps = _providers.TryGetValue(c.ProviderType, out var impl)
                    ? impl.Capabilities
                    : PhoneProviderCapabilities.ForProviderType(c.ProviderType);
                return (c, caps);
            })
            .ToArray();
    }

    public async Task<PhoneProviderTestResult> TestProviderConnectionAsync(
        Guid providerId,
        CancellationToken cancellationToken = default)
    {
        var config = await _providerRepository.GetByIdAsync(providerId, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Phone provider '{providerId}' was not found.");

        if (!_providers.TryGetValue(config.ProviderType, out var impl))
        {
            return new PhoneProviderTestResult(false, BuiltInPhoneProviders.Stage2NotEnabledMessage);
        }

        return await impl.TestConnectionAsync(config, cancellationToken).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<PhoneProfile>> ListAsync(
        PhoneQueryFilter? filter = null,
        CancellationToken cancellationToken = default) =>
        _phoneRepository.QueryAsync(filter ?? new PhoneQueryFilter(), cancellationToken);

    public Task<PhoneProfile?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        _phoneRepository.GetByIdAsync(id, cancellationToken);

    public async Task<PhoneProfile> CreateAsync(
        CreatePhoneProfileRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Enum.IsDefined(request.OsType))
        {
            throw new ArgumentOutOfRangeException(nameof(request), request.OsType, "Unsupported phone OS type.");
        }

        var providerId = request.ProviderId ?? BuiltInPhoneProviders.SimulatedId;
        var providerConfig = await _providerRepository.GetByIdAsync(providerId, cancellationToken).ConfigureAwait(false)
            ?? throw new ArgumentException($"Phone provider '{providerId}' does not exist.", nameof(request));

        EnsureOsSupported(providerConfig, request.OsType);
        await ValidateGroupAndTagsAsync(request.GroupId, request.TagIds, cancellationToken).ConfigureAwait(false);

        var resolvedNetworkMode = request.NetworkMode ?? (
            request.VpnProfileId.HasValue ? ProfileNetworkMode.Vpn
            : request.ProxyId.HasValue ? ProfileNetworkMode.Proxy
            : ProfileNetworkMode.Direct);
        if (!Enum.IsDefined(resolvedNetworkMode))
        {
            throw new ArgumentOutOfRangeException(nameof(request), resolvedNetworkMode, "Unsupported phone network mode.");
        }

        Guid? resolvedProxyId = resolvedNetworkMode == ProfileNetworkMode.Proxy ? request.ProxyId : null;
        Guid? resolvedVpnId = resolvedNetworkMode == ProfileNetworkMode.Vpn ? request.VpnProfileId : null;

        string? networkTimezone = null;
        string? networkLocale = null;
        if (resolvedNetworkMode == ProfileNetworkMode.Proxy && resolvedProxyId.HasValue)
        {
            var proxy = await _proxyRepository.GetByIdAsync(resolvedProxyId.Value, cancellationToken).ConfigureAwait(false)
                ?? throw new ArgumentException($"Proxy '{resolvedProxyId.Value}' does not exist.", nameof(request));

            if (proxy.ProxyType != ProxyType.Direct)
            {
                networkTimezone = TimezoneLocaleHelper.FirstNonEmptyNonAuto(proxy.Timezone);
                networkLocale = TimezoneLocaleHelper.FirstNonEmptyNonAuto(
                    proxy.Locale,
                    CountryToLocaleMapper.Resolve(proxy.CountryCode));
            }
        }
        else if (resolvedNetworkMode == ProfileNetworkMode.Vpn)
        {
            if (!resolvedVpnId.HasValue || resolvedVpnId.Value == Guid.Empty)
            {
                throw new ArgumentException("VpnProfileId là bắt buộc khi chọn chế độ mạng VPN.", nameof(request));
            }

            if (_vpnProfileRepository is not null)
            {
                var vpn = await _vpnProfileRepository.GetByIdAsync(resolvedVpnId.Value, cancellationToken).ConfigureAwait(false)
                    ?? throw new ArgumentException($"Cấu hình VPN '{resolvedVpnId.Value}' không tồn tại.", nameof(request));
                networkTimezone = TimezoneLocaleHelper.FirstNonEmptyNonAuto(vpn.Timezone);
                networkLocale = TimezoneLocaleHelper.FirstNonEmptyNonAuto(
                    vpn.Locale,
                    CountryToLocaleMapper.Resolve(vpn.CountryCode));
            }
        }

        MobileDeviceSpec spec;
        if (request.DeviceSpec is not null)
        {
            spec = request.DeviceSpec;
            if (spec.OsType != request.OsType)
            {
                throw new ArgumentException(
                    $"DeviceSpec OsType '{spec.OsType}' does not match requested OsType '{request.OsType}'.",
                    nameof(request));
            }

            var violations = _specGenerator.ValidateConsistency(spec);
            if (violations.Count > 0)
            {
                throw new ArgumentException($"Invalid MobileDeviceSpec: {string.Join("; ", violations)}", nameof(request));
            }
        }
        else
        {
            var tz = TimezoneLocaleHelper.FirstNonEmptyNonAuto(request.Timezone, networkTimezone);
            var loc = TimezoneLocaleHelper.FirstNonEmptyNonAuto(request.Locale, networkLocale);
            spec = _specGenerator.Generate(request.OsType, request.Seed, request.PreferredBrand, tz, loc);
        }

        var phoneId = Guid.NewGuid();
        var dataDir = GetPhoneDataDirectory(phoneId);
        Directory.CreateDirectory(dataDir);

        var phone = new PhoneProfile
        {
            Id = phoneId,
            Name = string.IsNullOrWhiteSpace(request.Name) ? phoneId.ToString("D") : request.Name.Trim(),
            OsType = request.OsType,
            ProviderId = providerConfig.Id,
            RemoteDeviceId = NormalizeOptional(request.RemoteDeviceId),
            GroupId = request.GroupId,
            ProxyId = resolvedProxyId,
            NetworkMode = resolvedNetworkMode,
            VpnProfileId = resolvedVpnId,
            UseSimulatedSim = request.UseSimulatedSim,
            Tags = request.TagIds?.Distinct().ToArray() ?? [],
            Notes = NormalizeOptional(request.Notes),
            DataDirectory = dataDir,
            DeviceSpec = spec,
            RamMode = request.RamMode,
            BootstrapApps = request.BootstrapApps?.ToList() ?? [],
            InstalledBootstrapApps = [],
            Status = PhoneStatus.Stopped,
        };

        try
        {
            return await _phoneRepository.CreateAsync(phone, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            TryDeleteDirectory(dataDir);
            throw;
        }
    }

    public async Task<PhoneProfile> UpdateAsync(
        Guid id,
        UpdatePhoneProfileRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var phone = await _phoneRepository.GetByIdAsync(id, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Phone profile '{id}' was not found.");

        if (request.Name is not null)
        {
            if (string.IsNullOrWhiteSpace(request.Name))
            {
                throw new ArgumentException("Phone name cannot be empty.", nameof(request));
            }

            phone.Name = request.Name.Trim();
        }

        if (request.ProviderId.HasValue)
        {
            var providerConfig = await _providerRepository.GetByIdAsync(request.ProviderId.Value, cancellationToken).ConfigureAwait(false)
                ?? throw new ArgumentException($"Phone provider '{request.ProviderId.Value}' does not exist.", nameof(request));
            EnsureOsSupported(providerConfig, phone.OsType);
            phone.ProviderId = providerConfig.Id;
        }

        if (request.ClearGroup)
        {
            phone.GroupId = null;
        }
        else if (request.GroupId.HasValue)
        {
            if (request.GroupId.Value == Guid.Empty)
            {
                phone.GroupId = null;
            }
            else
            {
                await ValidateGroupAndTagsAsync(request.GroupId.Value, null, cancellationToken).ConfigureAwait(false);
                phone.GroupId = request.GroupId.Value;
            }
        }

        if (request.ClearProxy)
        {
            phone.ProxyId = null;
            if (request.NetworkMode is null && phone.NetworkMode == ProfileNetworkMode.Proxy)
            {
                phone.NetworkMode = ProfileNetworkMode.Direct;
            }
        }
        else if (request.ProxyId.HasValue)
        {
            if (request.ProxyId.Value == Guid.Empty)
            {
                phone.ProxyId = null;
                if (request.NetworkMode is null && phone.NetworkMode == ProfileNetworkMode.Proxy)
                {
                    phone.NetworkMode = ProfileNetworkMode.Direct;
                }
            }
            else
            {
                var proxy = await _proxyRepository.GetByIdAsync(request.ProxyId.Value, cancellationToken).ConfigureAwait(false)
                    ?? throw new ArgumentException($"Proxy '{request.ProxyId.Value}' does not exist.", nameof(request));
                phone.ProxyId = proxy.Id;
                if (request.NetworkMode is null)
                {
                    phone.NetworkMode = ProfileNetworkMode.Proxy;
                    phone.VpnProfileId = null;
                }

                if (proxy.ProxyType != ProxyType.Direct)
                {
                    ApplyGeoIpToDeviceSpec(phone.DeviceSpec, proxy.Timezone, proxy.Locale, proxy.CountryCode);
                }
            }
        }

        if (request.ClearVpn)
        {
            phone.VpnProfileId = null;
            if (request.NetworkMode is null && phone.NetworkMode == ProfileNetworkMode.Vpn)
            {
                phone.NetworkMode = ProfileNetworkMode.Direct;
            }
        }
        else if (request.VpnProfileId.HasValue)
        {
            if (request.VpnProfileId.Value == Guid.Empty)
            {
                phone.VpnProfileId = null;
                if (request.NetworkMode is null && phone.NetworkMode == ProfileNetworkMode.Vpn)
                {
                    phone.NetworkMode = ProfileNetworkMode.Direct;
                }
            }
            else
            {
                if (_vpnProfileRepository is not null)
                {
                    var vpn = await _vpnProfileRepository.GetByIdAsync(request.VpnProfileId.Value, cancellationToken).ConfigureAwait(false)
                        ?? throw new ArgumentException($"Cấu hình VPN '{request.VpnProfileId.Value}' không tồn tại.", nameof(request));
                    ApplyGeoIpToDeviceSpec(phone.DeviceSpec, vpn.Timezone, vpn.Locale, vpn.CountryCode);
                }

                phone.VpnProfileId = request.VpnProfileId.Value;
                if (request.NetworkMode is null)
                {
                    phone.NetworkMode = ProfileNetworkMode.Vpn;
                    phone.ProxyId = null;
                }
            }
        }

        if (request.NetworkMode.HasValue)
        {
            if (!Enum.IsDefined(request.NetworkMode.Value))
            {
                throw new ArgumentOutOfRangeException(nameof(request), request.NetworkMode.Value, "Unsupported phone network mode.");
            }

            phone.NetworkMode = request.NetworkMode.Value;
            if (phone.NetworkMode == ProfileNetworkMode.Direct)
            {
                phone.ProxyId = null;
                phone.VpnProfileId = null;
            }
            else if (phone.NetworkMode == ProfileNetworkMode.Proxy)
            {
                phone.VpnProfileId = null;
            }
            else if (phone.NetworkMode == ProfileNetworkMode.Vpn)
            {
                phone.ProxyId = null;
                if (!phone.VpnProfileId.HasValue || phone.VpnProfileId.Value == Guid.Empty)
                {
                    throw new ArgumentException("VpnProfileId là bắt buộc khi chọn chế độ mạng VPN.", nameof(request));
                }

                if (_vpnProfileRepository is not null &&
                    await _vpnProfileRepository.GetByIdAsync(phone.VpnProfileId.Value, cancellationToken).ConfigureAwait(false) is null)
                {
                    throw new ArgumentException($"Cấu hình VPN '{phone.VpnProfileId.Value}' không tồn tại.", nameof(request));
                }
            }
        }

        if (request.UseSimulatedSim.HasValue)
        {
            phone.UseSimulatedSim = request.UseSimulatedSim.Value;
        }

        if (request.RemoteDeviceId is not null)
        {
            phone.RemoteDeviceId = NormalizeOptional(request.RemoteDeviceId);
        }

        if (request.Notes is not null)
        {
            phone.Notes = NormalizeOptional(request.Notes);
        }

        if (request.DeviceSpec is not null)
        {
            if (request.DeviceSpec.OsType != phone.OsType)
            {
                throw new ArgumentException(
                    $"DeviceSpec OsType '{request.DeviceSpec.OsType}' does not match phone OsType '{phone.OsType}'.",
                    nameof(request));
            }

            var violations = _specGenerator.ValidateConsistency(request.DeviceSpec);
            if (violations.Count > 0)
            {
                throw new ArgumentException($"Invalid MobileDeviceSpec: {string.Join("; ", violations)}", nameof(request));
            }

            phone.DeviceSpec = request.DeviceSpec;
        }

        if (request.RamMode.HasValue)
        {
            phone.RamMode = request.RamMode.Value;
        }

        if (request.BootstrapApps is not null)
        {
            phone.BootstrapApps = request.BootstrapApps.ToList();
        }

        if (request.TagIds is not null)
        {
            await ValidateGroupAndTagsAsync(null, request.TagIds, cancellationToken).ConfigureAwait(false);
        }

        await _phoneRepository.UpdateAsync(phone, cancellationToken).ConfigureAwait(false);
        if (request.TagIds is not null)
        {
            var distinct = request.TagIds.Distinct().ToArray();
            await _phoneRepository.SetTagsAsync(phone.Id, distinct, cancellationToken).ConfigureAwait(false);
            phone.Tags = distinct;
        }

        return phone;
    }

    public async Task<PhoneProfile> CloneAsync(
        Guid id,
        string? newName = null,
        CancellationToken cancellationToken = default)
    {
        var source = await _phoneRepository.GetByIdAsync(id, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Phone profile '{id}' was not found.");

        return await CreateAsync(new CreatePhoneProfileRequest
        {
            Name = string.IsNullOrWhiteSpace(newName) ? $"{source.Name} (Copy)" : newName.Trim(),
            OsType = source.OsType,
            ProviderId = source.ProviderId,
            GroupId = source.GroupId,
            ProxyId = source.ProxyId,
            NetworkMode = source.NetworkMode,
            VpnProfileId = source.VpnProfileId,
            UseSimulatedSim = source.UseSimulatedSim,
            TagIds = source.Tags,
            Notes = source.Notes,
            Timezone = source.DeviceSpec.Timezone,
            Locale = source.DeviceSpec.Locale,
            RamMode = source.RamMode,
            BootstrapApps = source.BootstrapApps.ToList(),
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> DeleteAsync(Guid id, bool force = false, CancellationToken cancellationToken = default)
    {
        var phone = await _phoneRepository.GetByIdAsync(id, cancellationToken).ConfigureAwait(false);
        if (phone is null)
        {
            return false;
        }

        if (_activeSessions.TryGetValue(id, out var active) && active.Session.Status == PhoneStatus.Running)
        {
            if (!force)
            {
                throw new InvalidOperationException($"Phone '{id}' is currently running. Stop it first or pass force=true.");
            }

            await StopAsync(id, cancellationToken).ConfigureAwait(false);
        }

        var deleted = await _phoneRepository.DeleteAsync(id, cancellationToken).ConfigureAwait(false);
        if (_providers.TryGetValue(PhoneProviderType.Simulated, out var simObj) && simObj is SimulatedPhoneProvider sim)
        {
            sim.ForgetRuntime(id);
        }

        TryDeleteDirectory(phone.DataDirectory);
        var defaultDir = GetPhoneDataDirectory(id);
        if (!string.Equals(defaultDir, phone.DataDirectory, StringComparison.OrdinalIgnoreCase))
        {
            TryDeleteDirectory(defaultDir);
        }

        return deleted;
    }

    public async Task<PhoneRuntimeSession> StartAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var phone = await _phoneRepository.GetByIdAsync(id, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Phone profile '{id}' was not found.");

        if (_activeSessions.TryGetValue(id, out var existing) && existing.Session.Status == PhoneStatus.Running)
        {
            throw new InvalidOperationException($"Phone '{id}' is already running.");
        }

        var (_, provider) = await ResolveProviderAsync(phone, cancellationToken).ConfigureAwait(false);

        var effectiveNetworkMode = phone.NetworkMode switch
        {
            ProfileNetworkMode.Vpn => ProfileNetworkMode.Vpn,
            ProfileNetworkMode.Proxy => ProfileNetworkMode.Proxy,
            _ when phone.ProxyId.HasValue => ProfileNetworkMode.Proxy,
            _ => ProfileNetworkMode.Direct,
        };

        ProxyServer? proxy = null;
        VpnProfile? vpnProfile = null;
        VpnTunnelSession? vpnSession = null;
        string? timezoneOverride = null;
        string? localeOverride = null;

        if (effectiveNetworkMode == ProfileNetworkMode.Proxy && phone.ProxyId.HasValue)
        {
            proxy = await _proxyRepository.GetByIdAsync(phone.ProxyId.Value, cancellationToken).ConfigureAwait(false);
        }
        else if (effectiveNetworkMode == ProfileNetworkMode.Vpn)
        {
            if (!phone.VpnProfileId.HasValue || _vpnProfileRepository is null)
            {
                throw new VpnUnreachableException(
                    "Thiết bị Cloud Phone đang ở chế độ VPN nhưng chưa gắn cấu hình VPN hợp lệ hoặc kho VPN chưa sẵn sàng.");
            }

            vpnProfile = await _vpnProfileRepository.GetByIdAsync(phone.VpnProfileId.Value, cancellationToken).ConfigureAwait(false);
            if (vpnProfile is null)
            {
                throw new VpnUnreachableException(
                    "Thiết bị Cloud Phone đang ở chế độ VPN nhưng cấu hình VPN đã bị xóa hoặc không còn tồn tại.");
            }

            if (_vpnTunnelManager is null)
            {
                throw new InvalidOperationException("Dịch vụ VPN Tunnel (sing-box) chưa được cấu hình cho Cloud Phone.");
            }

            if (_singBoxEngineManager is not null)
            {
                var binaryStatus = await _singBoxEngineManager.GetStatusAsync(cancellationToken).ConfigureAwait(false);
                if (!binaryStatus.IsReady)
                {
                    var installResult = await _singBoxEngineManager
                        .EnsureInstalledAsync(progress: null, cancellationToken)
                        .ConfigureAwait(false);
                    if (!installResult.Success)
                    {
                        throw new VpnBinaryMissingException(installResult.Message);
                    }
                }
            }

            var listenAddress = provider.ProviderType == PhoneProviderType.RedroidDocker
                ? _dockerBridgeAddressResolver()
                : "127.0.0.1";

            vpnSession = await _vpnTunnelManager
                .StartTunnelAsync(vpnProfile, listenAddress, cancellationToken)
                .ConfigureAwait(false);

            try
            {
                if (_vpnChecker is not null)
                {
                    VpnCheckResult vpnCheck;
                    using var killSwitchCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    killSwitchCts.CancelAfter(VpnSafetySettings.DefaultVpnKillSwitchTimeout);
                    try
                    {
                        vpnCheck = await _vpnChecker
                            .CheckTunnelPortAsync(vpnSession.LocalPort, listenAddress, killSwitchCts.Token)
                            .ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        vpnCheck = new VpnCheckResult(
                            IsOnline: false,
                            LatencyMs: null,
                            ExitIp: null,
                            CountryCode: null,
                            Timezone: null,
                            Locale: null,
                            ErrorMessage: $"Hết thời gian kiểm tra kết nối VPN ({(int)VpnSafetySettings.DefaultVpnKillSwitchTimeout.TotalSeconds}s).",
                            CheckedAt: DateTimeOffset.UtcNow);
                    }

                    if (!vpnCheck.IsOnline)
                    {
                        vpnProfile.Status = VpnStatus.Dead;
                        vpnProfile.LatencyMs = null;
                        await TryUpdateVpnProfileAsync(vpnProfile).ConfigureAwait(false);

                        var detail = string.IsNullOrWhiteSpace(vpnCheck.ErrorMessage)
                            ? "không phản hồi"
                            : vpnCheck.ErrorMessage;
                        throw new VpnUnreachableException(
                            $"Đã chặn mở Cloud Phone để bảo vệ IP thật: Kết nối VPN không khả dụng ({detail}).");
                    }

                    vpnProfile.Status = VpnStatus.Live;
                    vpnProfile.LatencyMs = vpnCheck.LatencyMs;
                    if (!string.IsNullOrWhiteSpace(vpnCheck.ExitIp)) vpnProfile.LastCheckedIp = vpnCheck.ExitIp;
                    if (!string.IsNullOrWhiteSpace(vpnCheck.CountryCode)) vpnProfile.CountryCode = vpnCheck.CountryCode;
                    if (!string.IsNullOrWhiteSpace(vpnCheck.Timezone)) vpnProfile.Timezone = vpnCheck.Timezone;
                    if (!string.IsNullOrWhiteSpace(vpnCheck.Locale)) vpnProfile.Locale = vpnCheck.Locale;
                    await TryUpdateVpnProfileAsync(vpnProfile).ConfigureAwait(false);
                }

                timezoneOverride = TimezoneLocaleHelper.FirstNonEmptyNonAuto(vpnProfile.Timezone);
                localeOverride = TimezoneLocaleHelper.FirstNonEmptyNonAuto(
                    vpnProfile.Locale,
                    CountryToLocaleMapper.Resolve(vpnProfile.CountryCode));

                if (timezoneOverride is not null || localeOverride is not null)
                {
                    ApplyGeoIpToDeviceSpec(phone.DeviceSpec, vpnProfile.Timezone, vpnProfile.Locale, vpnProfile.CountryCode);
                }
            }
            catch
            {
                await SafeStopTunnelAsync(vpnSession.TunnelId).ConfigureAwait(false);
                throw;
            }
        }

        PhoneRuntimeSession session;
        try
        {
            var startRequest = new PhoneStartRequest(
                Proxy: proxy,
                TimezoneOverride: timezoneOverride,
                LocaleOverride: localeOverride,
                NetworkMode: effectiveNetworkMode,
                VpnProfile: vpnProfile,
                VpnLocalPort: vpnSession?.LocalPort,
                UseSimulatedSim: phone.UseSimulatedSim);

            session = await provider.StartAsync(phone, startRequest, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            if (vpnSession is not null)
            {
                await SafeStopTunnelAsync(vpnSession.TunnelId).ConfigureAwait(false);
            }

            if (phone.Status is PhoneStatus.Running or PhoneStatus.Booting or PhoneStatus.Rebooting)
            {
                phone.Status = PhoneStatus.Stopped;
                try
                {
                    await _phoneRepository.UpdateAsync(phone, CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                }
            }

            throw;
        }

        if (vpnSession is not null)
        {
            _activeVpnTunnels[id] = vpnSession;
        }

        _activeSessions[id] = (provider.ProviderType, session);

        phone.Status = session.Status;
        phone.LastStartedAtUtc = session.StartedAtUtc;
        await _phoneRepository.UpdateAsync(phone, cancellationToken).ConfigureAwait(false);

        await InstallPendingBootstrapAppsAsync(phone, provider, cancellationToken).ConfigureAwait(false);
        return session;
    }

    public PhoneBootstrapInstallSummary? GetLastBootstrapSummary(Guid id) =>
        _lastBootstrapSummaries.TryGetValue(id, out var summary) ? summary : null;

    public async Task<PhoneBootstrapInstallSummary> RetryBootstrapAppsAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var phone = await _phoneRepository.GetByIdAsync(id, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Phone profile '{id}' was not found.");

        if (!_activeSessions.ContainsKey(id))
        {
            throw new InvalidOperationException($"Thiết bị '{phone.Name}' chưa chạy. Vui lòng bấm Mở trước khi thử cài lại ứng dụng.");
        }

        var (_, provider) = await ResolveProviderAsync(phone, cancellationToken).ConfigureAwait(false);
        return await InstallPendingBootstrapAppsAsync(phone, provider, cancellationToken).ConfigureAwait(false);
    }

    private async Task<PhoneBootstrapInstallSummary> InstallPendingBootstrapAppsAsync(
        PhoneProfile phone,
        IPhoneProvider provider,
        CancellationToken cancellationToken)
    {
        if (phone.BootstrapApps.Count == 0)
        {
            var empty = new PhoneBootstrapInstallSummary(phone.Id, 0, 0, 0, []);
            _lastBootstrapSummaries[phone.Id] = empty;
            return empty;
        }

        var pending = phone.BootstrapApps
            .Where(app => !phone.InstalledBootstrapApps.Any(rec =>
                string.Equals(rec.PackageId, app.PackageId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(rec.VersionName, app.VersionName, StringComparison.OrdinalIgnoreCase)))
            .ToArray();

        if (pending.Length == 0)
        {
            var upToDate = new PhoneBootstrapInstallSummary(phone.Id, 0, 0, 0, []);
            _lastBootstrapSummaries[phone.Id] = upToDate;
            return upToDate;
        }

        var updated = false;
        var results = new List<PhoneBootstrapInstallItemResult>(pending.Length);
        var succeededCount = 0;
        var failedCount = 0;

        for (var i = 0; i < pending.Length; i++)
        {
            var app = pending[i];
            BootstrapProgressChanged?.Invoke(
                this,
                new PhoneBootstrapProgressEventArgs(
                    phone.Id,
                    $"Đang cài ứng dụng lần đầu: {app.DisplayName} ({i + 1}/{pending.Length})...",
                    i + 1,
                    pending.Length,
                    app.PackageId,
                    IsError: false,
                    IsCompleted: false,
                    SucceededCount: succeededCount,
                    FailedCount: failedCount));

            try
            {
                if (provider.ProviderType == PhoneProviderType.RedroidDocker)
                {
                    if (_appPackageManager is null)
                    {
                        throw new InvalidOperationException("Chưa cấu hình IPhoneAppPackageManager.");
                    }

                    var apkPath = await _appPackageManager.EnsureApkAvailableAsync(app, progress: null, cancellationToken)
                        .ConfigureAwait(false);
                    await provider.InstallAppAsync(
                        phone.Id,
                        new PhoneInstallAppRequest(app.PackageId, app.DisplayName, app.VersionName, apkPath),
                        cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await provider.InstallAppAsync(
                        phone.Id,
                        new PhoneInstallAppRequest(app.PackageId, $"{app.DisplayName} ({app.VersionName})", app.VersionName),
                        cancellationToken).ConfigureAwait(false);
                }

                phone.InstalledBootstrapApps.Add(new PhoneBootstrapInstallRecord(
                    app.PackageId,
                    app.VersionName,
                    DateTimeOffset.UtcNow));
                updated = true;
                succeededCount++;
                results.Add(new PhoneBootstrapInstallItemResult(
                    app.AppId,
                    app.PackageId,
                    app.DisplayName,
                    app.VersionName,
                    Succeeded: true));
            }
            catch (Exception ex)
            {
                failedCount++;
                var errorMessage = FormatBootstrapErrorMessage(ex);
                results.Add(new PhoneBootstrapInstallItemResult(
                    app.AppId,
                    app.PackageId,
                    app.DisplayName,
                    app.VersionName,
                    Succeeded: false,
                    ErrorMessage: errorMessage));

                BootstrapProgressChanged?.Invoke(
                    this,
                    new PhoneBootstrapProgressEventArgs(
                        phone.Id,
                        $"Lỗi cài {app.DisplayName}: {errorMessage}",
                        i + 1,
                        pending.Length,
                        app.PackageId,
                        IsError: true,
                        IsCompleted: false,
                        SucceededCount: succeededCount,
                        FailedCount: failedCount));
            }
        }

        if (updated)
        {
            await _phoneRepository.UpdateAsync(phone, cancellationToken).ConfigureAwait(false);
        }

        var summary = new PhoneBootstrapInstallSummary(
            phone.Id,
            pending.Length,
            succeededCount,
            failedCount,
            results);
        _lastBootstrapSummaries[phone.Id] = summary;

        BootstrapProgressChanged?.Invoke(
            this,
            new PhoneBootstrapProgressEventArgs(
                phone.Id,
                summary.FormatSummaryMessage(),
                pending.Length,
                pending.Length,
                string.Empty,
                IsError: summary.HasFailures,
                IsCompleted: true,
                SucceededCount: succeededCount,
                FailedCount: failedCount));

        return summary;
    }

    private static string FormatBootstrapErrorMessage(Exception ex)
    {
        var raw = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message.Trim();
        if (raw.Contains("INSTALL_FAILED_NO_MATCHING_ABIS", StringComparison.OrdinalIgnoreCase) &&
            !raw.Contains("build-redroid-arm.sh", StringComparison.OrdinalIgnoreCase))
        {
            return $"{raw} (Gợi ý: dựng image Redroid có libndk_translation bằng scripts/build-redroid-arm.sh hoặc chọn file .apk x86_64).";
        }

        return raw;
    }

    public async Task<bool> StopAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var phone = await _phoneRepository.GetByIdAsync(id, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Phone profile '{id}' was not found.");

        if (_scrcpyLauncher is not null)
        {
            try
            {
                await _scrcpyLauncher.CloseAsync(id, CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
            }
        }

        var stopped = false;
        try
        {
            var (_, provider) = await ResolveProviderAsync(phone, cancellationToken).ConfigureAwait(false);
            stopped = await provider.StopAsync(id, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await StopPhoneVpnTunnelAsync(id).ConfigureAwait(false);
            _activeSessions.TryRemove(id, out _);

            if (phone.Status != PhoneStatus.Stopped)
            {
                phone.Status = PhoneStatus.Stopped;
                try
                {
                    await _phoneRepository.UpdateAsync(phone, CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                }
            }
        }

        return stopped;
    }

    public async Task<PhoneRuntimeSession> RebootAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var phone = await _phoneRepository.GetByIdAsync(id, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Phone profile '{id}' was not found.");

        var (_, provider) = await ResolveProviderAsync(phone, cancellationToken).ConfigureAwait(false);
        var session = await provider.RebootAsync(id, cancellationToken).ConfigureAwait(false);
        _activeSessions[id] = (provider.ProviderType, session);

        phone.Status = session.Status;
        phone.LastStartedAtUtc = session.StartedAtUtc;
        await _phoneRepository.UpdateAsync(phone, cancellationToken).ConfigureAwait(false);
        return session;
    }

    public PhoneRuntimeSession? GetSession(Guid id) =>
        _activeSessions.TryGetValue(id, out var entry) ? entry.Session : null;

    public async Task<PhoneTelemetry?> GetTelemetryAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var phone = await _phoneRepository.GetByIdAsync(id, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Phone profile '{id}' was not found.");

        var (_, provider) = await ResolveProviderAsync(phone, cancellationToken).ConfigureAwait(false);
        if (!_activeSessions.ContainsKey(id))
        {
            return null;
        }

        return await provider.GetTelemetryAsync(id, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<InstalledPhoneApp>> ListAppsAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var phone = await _phoneRepository.GetByIdAsync(id, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Phone profile '{id}' was not found.");

        var (_, provider) = await ResolveProviderAsync(phone, cancellationToken).ConfigureAwait(false);
        return await provider.ListAppsAsync(id, cancellationToken).ConfigureAwait(false);
    }

    public async Task<InstalledPhoneApp> InstallAppAsync(
        Guid id,
        PhoneInstallAppRequest request,
        CancellationToken cancellationToken = default)
    {
        var phone = await _phoneRepository.GetByIdAsync(id, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Phone profile '{id}' was not found.");

        var (_, provider) = await ResolveProviderAsync(phone, cancellationToken).ConfigureAwait(false);
        return await provider.InstallAppAsync(id, request, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> UninstallAppAsync(
        Guid id,
        string packageId,
        CancellationToken cancellationToken = default)
    {
        var phone = await _phoneRepository.GetByIdAsync(id, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Phone profile '{id}' was not found.");

        var (_, provider) = await ResolveProviderAsync(phone, cancellationToken).ConfigureAwait(false);
        return await provider.UninstallAppAsync(id, packageId, cancellationToken).ConfigureAwait(false);
    }

    public async Task SendInputAsync(
        Guid id,
        PhoneInputCommand command,
        CancellationToken cancellationToken = default)
    {
        var phone = await _phoneRepository.GetByIdAsync(id, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Phone profile '{id}' was not found.");

        var (_, provider) = await ResolveProviderAsync(phone, cancellationToken).ConfigureAwait(false);
        await provider.SendInputAsync(id, command, cancellationToken).ConfigureAwait(false);
    }

    public async Task<PhoneScreenCaptureResult> CaptureScreenAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var phone = await _phoneRepository.GetByIdAsync(id, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Phone profile '{id}' was not found.");

        var (_, provider) = await ResolveProviderAsync(phone, cancellationToken).ConfigureAwait(false);
        return await provider.CaptureScreenAsync(id, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<PhoneEventLogEntry>> GetEventLogAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var phone = await _phoneRepository.GetByIdAsync(id, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Phone profile '{id}' was not found.");

        var (_, provider) = await ResolveProviderAsync(phone, cancellationToken).ConfigureAwait(false);
        return await provider.GetEventLogAsync(id, cancellationToken).ConfigureAwait(false);
    }

    public async Task StopAllAsync(CancellationToken cancellationToken = default)
    {
        if (_scrcpyLauncher is not null)
        {
            try
            {
                await _scrcpyLauncher.CloseAllAsync(cancellationToken).ConfigureAwait(false);
            }
            catch
            {
            }
        }

        var activeIds = _activeSessions.Keys.Union(_activeVpnTunnels.Keys).Distinct().ToArray();
        foreach (var id in activeIds)
        {
            try
            {
                await StopAsync(id, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                await StopPhoneVpnTunnelAsync(id).ConfigureAwait(false);
                _activeSessions.TryRemove(id, out _);
            }
        }
    }

    private async Task StopPhoneVpnTunnelAsync(Guid phoneId)
    {
        if (_activeVpnTunnels.TryRemove(phoneId, out var tunnel))
        {
            await SafeStopTunnelAsync(tunnel.TunnelId).ConfigureAwait(false);
        }
    }

    private async Task SafeStopTunnelAsync(Guid tunnelId)
    {
        if (_vpnTunnelManager is null)
        {
            return;
        }

        try
        {
            await _vpnTunnelManager.StopTunnelAsync(tunnelId, CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private async Task TryUpdateVpnProfileAsync(VpnProfile vpn)
    {
        if (_vpnProfileRepository is null)
        {
            return;
        }

        try
        {
            await _vpnProfileRepository.UpdateAsync(vpn, CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private static void ApplyGeoIpToDeviceSpec(MobileDeviceSpec spec, string? timezone, string? locale, string? countryCode)
    {
        var tz = TimezoneLocaleHelper.FirstNonEmptyNonAuto(timezone);
        var loc = TimezoneLocaleHelper.FirstNonEmptyNonAuto(locale, CountryToLocaleMapper.Resolve(countryCode));
        if (tz is not null)
        {
            spec.Timezone = tz;
        }

        if (loc is not null)
        {
            spec.Locale = loc;
            var dash = loc.IndexOf('-');
            spec.Language = (dash > 0 ? loc[..dash] : loc).ToLowerInvariant();
        }
    }

    internal static string DefaultResolveDockerBridgeListenAddress()
    {
        if (OperatingSystem.IsLinux())
        {
            try
            {
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (!string.Equals(nic.Name, "docker0", StringComparison.OrdinalIgnoreCase) ||
                        nic.OperationalStatus != OperationalStatus.Up)
                    {
                        continue;
                    }

                    var ipv4 = nic.GetIPProperties().UnicastAddresses
                        .FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
                    if (ipv4 is not null)
                    {
                        return ipv4.Address.ToString();
                    }
                }
            }
            catch
            {
            }
        }

        return "0.0.0.0";
    }

    private async Task<(PhoneProviderConfig Config, IPhoneProvider Provider)> ResolveProviderAsync(
        PhoneProfile phone,
        CancellationToken cancellationToken)
    {
        var config = await _providerRepository.GetByIdAsync(phone.ProviderId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Phone provider '{phone.ProviderId}' does not exist.");

        if (!_providers.TryGetValue(config.ProviderType, out var provider))
        {
            throw new NotSupportedException(BuiltInPhoneProviders.Stage2NotEnabledMessage);
        }

        return (config, provider);
    }

    private async Task ValidateGroupAndTagsAsync(
        Guid? groupId,
        IReadOnlyList<Guid>? tagIds,
        CancellationToken cancellationToken)
    {
        if (groupId.HasValue && groupId.Value != Guid.Empty &&
            await _groupRepository.GetByIdAsync(groupId.Value, cancellationToken).ConfigureAwait(false) is null)
        {
            throw new ArgumentException($"Group '{groupId.Value}' does not exist.");
        }

        if (tagIds is not null)
        {
            foreach (var tagId in tagIds.Distinct())
            {
                if (await _tagRepository.GetByIdAsync(tagId, cancellationToken).ConfigureAwait(false) is null)
                {
                    throw new ArgumentException($"Tag '{tagId}' does not exist.");
                }
            }
        }
    }

    private static void EnsureOsSupported(PhoneProviderConfig config, PhoneOsType osType)
    {
        var supported = config.SupportedOs == PhoneOsSupport.Both ||
            (config.SupportedOs == PhoneOsSupport.Android && osType == PhoneOsType.Android) ||
            (config.SupportedOs == PhoneOsSupport.iOS && osType == PhoneOsType.iOS);

        if (!supported)
        {
            throw new ArgumentException(
                $"Provider '{config.Name}' ({config.SupportedOs}) does not support OS '{osType}'.");
        }
    }

    private string GetPhoneDataDirectory(Guid phoneId) =>
        Path.Combine(_storagePathProvider.ProfilesRootDirectory, "phones", phoneId.ToString("D"));

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
        }
    }
}
