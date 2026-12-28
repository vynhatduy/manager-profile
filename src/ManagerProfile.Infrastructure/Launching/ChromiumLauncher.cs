using System.Collections.Concurrent;
using ManagerProfile.Core.Browsers;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Fingerprint;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Launching;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Proxies;
using ManagerProfile.Platform.Browsers;
using ManagerProfile.Platform.Processes;

namespace ManagerProfile.Infrastructure.Launching;

public sealed class ChromiumLauncher : IBrowserLauncher
{
    private readonly ILocalProxyBridge _proxyBridge;
    private readonly IChromiumArgumentBuilder _argumentBuilder;
    private readonly DebugPortAllocator _portAllocator;
    private readonly Func<ICdpClient> _cdpClientFactory;
    private readonly IBrowserProcessStarter? _processStarter;
    private readonly IProcessManager? _processManager;
    private readonly bool _ownsProcessManager;
    private readonly IProfileRepository? _profileRepository;
    private readonly IProxyCheckerService? _proxyChecker;
    private readonly IAppSettingsRepository? _settingsRepository;
    private readonly IProxyRepository? _proxyRepository;
    private readonly IVpnProfileRepository? _vpnProfileRepository;
    private readonly IVpnTunnelManager? _vpnTunnelManager;
    private readonly ISingBoxEngineManager? _singBoxEngineManager;
    private readonly IVpnCheckerService? _vpnChecker;
    private readonly IFileSystemProbe _fileSystemProbe;
    private readonly ChromiumLauncherOptions _options;
    private readonly ConcurrentDictionary<Guid, BrowserLaunchSession> _sessions = new();
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _statusGates = new();

    public ChromiumLauncher(
        ILocalProxyBridge proxyBridge,
        IChromiumArgumentBuilder? argumentBuilder = null,
        DebugPortAllocator? portAllocator = null,
        Func<ICdpClient>? cdpClientFactory = null,
        IBrowserProcessStarter? processStarter = null,
        IFileSystemProbe? fileSystemProbe = null,
        ChromiumLauncherOptions? options = null,
        IProcessManager? processManager = null,
        IProfileRepository? profileRepository = null,
        IProxyCheckerService? proxyChecker = null,
        IAppSettingsRepository? settingsRepository = null,
        IProxyRepository? proxyRepository = null,
        IVpnProfileRepository? vpnProfileRepository = null,
        IVpnTunnelManager? vpnTunnelManager = null,
        ISingBoxEngineManager? singBoxEngineManager = null,
        IVpnCheckerService? vpnChecker = null)
    {
        ArgumentNullException.ThrowIfNull(proxyBridge);

        _proxyBridge = proxyBridge;
        _argumentBuilder = argumentBuilder ?? new ChromiumArgumentBuilder();
        _portAllocator = portAllocator ?? new DebugPortAllocator();
        _cdpClientFactory = cdpClientFactory ?? (() => new CdpClient());
        _fileSystemProbe = fileSystemProbe ?? new SystemFileSystemProbe();
        _options = options ?? new ChromiumLauncherOptions();
        _profileRepository = profileRepository;
        _proxyChecker = proxyChecker;
        _settingsRepository = settingsRepository;
        _proxyRepository = proxyRepository;
        _vpnProfileRepository = vpnProfileRepository;
        _vpnTunnelManager = vpnTunnelManager;
        _singBoxEngineManager = singBoxEngineManager;
        _vpnChecker = vpnChecker;

        if (processManager is not null)
        {
            _processManager = processManager;
            _ownsProcessManager = false;
            _processStarter = processStarter;
        }
        else if (processStarter is not null)
        {
            _processManager = null;
            _ownsProcessManager = false;
            _processStarter = processStarter;
        }
        else
        {
            _processManager = ProcessManagerFactory.Create();
            _ownsProcessManager = true;
            _processStarter = null;
        }
    }

    public event EventHandler<BrowserSessionStoppedEventArgs>? SessionStopped;

    public IReadOnlyList<IBrowserLaunchSession> ActiveSessions => _sessions.Values.Cast<IBrowserLaunchSession>().ToArray();

    public IBrowserLaunchSession? GetSession(Guid profileId) =>
        _sessions.TryGetValue(profileId, out var session) ? session : null;

    public ManagedProcessSnapshot? GetProcessSnapshot(Guid profileId)
    {
        if (_processManager is not null)
        {
            return _processManager.GetSnapshot(profileId);
        }

        if (_sessions.TryGetValue(profileId, out var session))
        {
            var alive = session.IsRunning;
            return new ManagedProcessSnapshot(
                ProfileId: profileId,
                ProcessId: session.ProcessId,
                ProcessGroupId: null,
                IsAlive: alive,
                MemoryBytes: 0L,
                ProcessCount: alive ? 1 : 0,
                StartedAt: session.StartedAt);
        }

        return null;
    }

    public IReadOnlyList<ManagedProcessSnapshot> GetProcessSnapshots()
    {
        if (_processManager is not null)
        {
            return _processManager.GetAllSnapshots();
        }

        return _sessions.Values
            .Select(session =>
            {
                var alive = session.IsRunning;
                return new ManagedProcessSnapshot(
                    ProfileId: session.ProfileId,
                    ProcessId: session.ProcessId,
                    ProcessGroupId: null,
                    IsAlive: alive,
                    MemoryBytes: 0L,
                    ProcessCount: alive ? 1 : 0,
                    StartedAt: session.StartedAt);
            })
            .ToArray();
    }

    public async Task<IBrowserLaunchSession> LaunchAsync(
        BrowserLaunchRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Profile);
        ArgumentNullException.ThrowIfNull(request.BrowserCore);

        var profileId = request.Profile.Id;
        if (profileId == Guid.Empty)
        {
            throw new ArgumentException("Profile Id cannot be empty.", nameof(request));
        }

        if (_sessions.ContainsKey(profileId))
        {
            throw new InvalidOperationException($"Profile '{profileId}' is already running.");
        }

        var executablePath = request.BrowserCore.ExecutablePath;
        if (string.IsNullOrWhiteSpace(executablePath) || !_fileSystemProbe.FileExists(executablePath))
        {
            throw new FileNotFoundException($"Browser executable not found: '{executablePath}'.", executablePath);
        }

        var rawUserDataDir = string.IsNullOrWhiteSpace(request.UserDataDirOverride)
            ? request.Profile.UserDataDir
            : request.UserDataDirOverride.Trim();
        if (string.IsNullOrWhiteSpace(rawUserDataDir))
        {
            throw new ArgumentException("UserDataDir cannot be empty.", nameof(request));
        }

        var userDataDir = Path.GetFullPath(rawUserDataDir);
        EnsureNotSystemBrowserConfigDir(userDataDir);
        Directory.CreateDirectory(userDataDir);
        Directory.CreateDirectory(Path.Combine(userDataDir, "Default"));

        if (request.BrowserCore.EngineType != request.Profile.BrowserEngine)
        {
            throw new InvalidOperationException(
                $"Browser core engine mismatch for profile '{request.Profile.Name}': expected '{request.Profile.BrowserEngine}', got '{request.BrowserCore.EngineType}'.");
        }

        var engineType = request.Profile.BrowserEngine;
        if (engineType == BrowserEngineType.PortableChromium)
        {
            _fileSystemProbe.EnsureExecutable(executablePath);
        }

        var fingerprint = ResolveFingerprint(request);
        var resourceLimits = request.ResourceLimits ?? ResourceLimitConfig.FromJson(request.Profile.ResourceLimitJson);
        var effectiveNetworkMode = request.Profile.NetworkMode switch
        {
            ProfileNetworkMode.Vpn => ProfileNetworkMode.Vpn,
            ProfileNetworkMode.Proxy => ProfileNetworkMode.Proxy,
            _ when request.Proxy is not null && request.Proxy.ProxyType != ProxyType.Direct => ProfileNetworkMode.Proxy,
            _ => ProfileNetworkMode.Direct,
        };

        var effectiveProxy = effectiveNetworkMode == ProfileNetworkMode.Proxy &&
                             request.Proxy is not null &&
                             request.Proxy.ProxyType != ProxyType.Direct
            ? CloneProxy(request.Proxy)
            : null;

        VpnProfile? effectiveVpn = null;
        if (effectiveNetworkMode == ProfileNetworkMode.Vpn)
        {
            effectiveVpn = request.VpnProfile is not null
                ? CloneVpnProfile(request.VpnProfile)
                : null;
            if (effectiveVpn is null && request.Profile.VpnProfileId.HasValue && _vpnProfileRepository is not null)
            {
                var loadedVpn = await _vpnProfileRepository
                    .GetByIdAsync(request.Profile.VpnProfileId.Value, cancellationToken)
                    .ConfigureAwait(false);
                if (loadedVpn is not null)
                {
                    effectiveVpn = CloneVpnProfile(loadedVpn);
                }
            }

            if (effectiveVpn is null)
            {
                throw new VpnUnreachableException(
                    "Hồ sơ đang ở chế độ VPN nhưng chưa gắn cấu hình VPN hợp lệ hoặc cấu hình đã bị xóa.");
            }

            if (_vpnTunnelManager is null)
            {
                throw new InvalidOperationException("Dịch vụ VPN Tunnel (sing-box) chưa được cấu hình.");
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
        }

        if (effectiveProxy is not null && _proxyChecker is not null)
        {
            var killSwitchEnabled = request.KillSwitchOverride
                ?? await IsKillSwitchEnabledAsync(cancellationToken).ConfigureAwait(false);
            var rotatedAndOnline = false;

            if (request.AutoRotateBeforeLaunch &&
                effectiveProxy.Id != Guid.Empty &&
                !string.IsNullOrWhiteSpace(effectiveProxy.RotateIpUrl))
            {
                var rotateResult = await _proxyChecker.RotateIpAsync(effectiveProxy.Id, cancellationToken).ConfigureAwait(false);
                if (rotateResult.Success && rotateResult.CheckResult is { IsOnline: true } rotateCheck)
                {
                    ApplyCheckResult(effectiveProxy, rotateCheck, rotateResult.RotatedAtUtc);
                    rotatedAndOnline = true;
                }
                else if (killSwitchEnabled && !request.BypassKillSwitch)
                {
                    var detail = string.IsNullOrWhiteSpace(rotateResult.ErrorMessage)
                        ? "không thể đổi IP"
                        : rotateResult.ErrorMessage;
                    throw new ProxyUnreachableException(
                        $"Đã chặn mở trình duyệt để bảo vệ IP thật: Proxy không khả dụng hoặc sai xác thực ({detail}).");
                }
            }

            if (!rotatedAndOnline && killSwitchEnabled && !request.BypassKillSwitch)
            {
                ProxyCheckResult checkResult;
                using var killSwitchCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                killSwitchCts.CancelAfter(ProxySafetySettings.DefaultKillSwitchTimeout);
                try
                {
                    checkResult = await _proxyChecker.CheckAsync(effectiveProxy, killSwitchCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    checkResult = new ProxyCheckResult(
                        IsOnline: false,
                        LatencyMs: null,
                        ExitIp: null,
                        CountryCode: null,
                        Timezone: null,
                        Locale: null,
                        ErrorMessage: $"Hết thời gian kiểm tra proxy ({(int)ProxySafetySettings.DefaultKillSwitchTimeout.TotalSeconds}s).",
                        CheckedAt: DateTimeOffset.UtcNow);
                }

                if (!checkResult.IsOnline)
                {
                    effectiveProxy.Status = ProxyStatus.Offline;
                    effectiveProxy.LatencyMs = null;
                    effectiveProxy.LastCheckedAt = checkResult.CheckedAt;
                    await TryUpdateProxyAsync(effectiveProxy).ConfigureAwait(false);

                    var detail = string.IsNullOrWhiteSpace(checkResult.ErrorMessage)
                        ? "không phản hồi"
                        : checkResult.ErrorMessage;
                    throw new ProxyUnreachableException(
                        $"Đã chặn mở trình duyệt để bảo vệ IP thật: Proxy không khả dụng hoặc sai xác thực ({detail}).");
                }

                ApplyCheckResult(effectiveProxy, checkResult, effectiveProxy.LastRotatedAtUtc);
                await TryUpdateProxyAsync(effectiveProxy).ConfigureAwait(false);
            }
        }

        var debugPort = _portAllocator.Allocate();
        IProxyBridgeSession? proxySession = null;
        VpnTunnelSession? vpnSession = null;
        IBrowserProcessHandle? processHandle = null;
        ICdpClient? cdpClient = null;

        try
        {
            if (effectiveNetworkMode == ProfileNetworkMode.Proxy && effectiveProxy is not null)
            {
                proxySession = await _proxyBridge.StartAsync(effectiveProxy, cancellationToken).ConfigureAwait(false);
            }
            else if (effectiveNetworkMode == ProfileNetworkMode.Vpn && effectiveVpn is not null && _vpnTunnelManager is not null)
            {
                vpnSession = await _vpnTunnelManager.StartTunnelAsync(effectiveVpn, cancellationToken).ConfigureAwait(false);

                var killSwitchEnabled = request.KillSwitchOverride
                    ?? await IsKillSwitchEnabledAsync(cancellationToken).ConfigureAwait(false);
                if (killSwitchEnabled && !request.BypassKillSwitch && _vpnChecker is not null)
                {
                    VpnCheckResult vpnCheck;
                    using var vpnKillSwitchCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    vpnKillSwitchCts.CancelAfter(VpnSafetySettings.DefaultVpnKillSwitchTimeout);
                    try
                    {
                        vpnCheck = await _vpnChecker
                            .CheckTunnelPortAsync(vpnSession.LocalPort, vpnKillSwitchCts.Token)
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
                        effectiveVpn.Status = VpnStatus.Dead;
                        effectiveVpn.LatencyMs = null;
                        await TryUpdateVpnAsync(effectiveVpn).ConfigureAwait(false);

                        var detail = string.IsNullOrWhiteSpace(vpnCheck.ErrorMessage)
                            ? "không phản hồi"
                            : vpnCheck.ErrorMessage;
                        throw new VpnUnreachableException(
                            $"Đã chặn mở trình duyệt để bảo vệ IP thật: Kết nối VPN không khả dụng ({detail}).");
                    }

                    ApplyVpnCheckResult(effectiveVpn, vpnCheck);
                    await TryUpdateVpnAsync(effectiveVpn).ConfigureAwait(false);
                }
            }

            var effectiveStartupUrls = request.StartupUrls.Count > 0
                ? request.StartupUrls
                : StartupUrlsHelper.Parse(request.Profile.StartupUrlsJson, request.Profile.StartupUrl);

            var autoDisableSandbox = ShouldAutoDisableSandboxOnLinux(executablePath, request.BrowserCore);
            var effectiveDisableSandbox = _options.DisableSandbox || autoDisableSandbox;
            var effectiveDisableSetuidSandbox = autoDisableSandbox;

            var args = _argumentBuilder.Build(new ChromiumArgumentContext
            {
                ProfileId = profileId,
                EngineType = engineType,
                BrowserVersion = request.BrowserCore.Version,
                UserDataDir = userDataDir,
                RemoteDebuggingPort = debugPort,
                LocalProxyPort = vpnSession?.LocalPort ?? proxySession?.LocalPort,
                Fingerprint = fingerprint,
                ResourceLimits = resourceLimits,
                ExtensionPaths = request.ExtensionPaths,
                WindowBounds = request.WindowBounds,
                Headless = request.Headless,
                DisableBraveShieldsAndRewards = request.DisableBraveShieldsAndRewards,
                DisableSandbox = effectiveDisableSandbox,
                DisableSetuidSandbox = effectiveDisableSetuidSandbox,
                DisableDevShmUsage = _options.DisableDevShmUsage,
                StartUrl = string.IsNullOrWhiteSpace(request.StartUrl) ? request.Profile.StartupUrl : request.StartUrl,
                StartupUrls = effectiveStartupUrls,
                ExtraArguments = request.ExtraArguments,
            });

            processHandle = _processManager is not null
                ? _processManager.Start(
                    profileId,
                    executablePath,
                    args,
                    launchOptions: new ProcessLaunchOptions(resourceLimits.CpuPriority, resourceLimits.MaxMemoryMb))
                : _processStarter!.Start(executablePath, args);

            cdpClient = _cdpClientFactory();

            var versionInfo = await WaitForCdpOrProcessExitAsync(
                    cdpClient,
                    debugPort,
                    processHandle,
                    executablePath,
                    _options.CdpReadyTimeout,
                    cancellationToken)
                .ConfigureAwait(false);

            await cdpClient
                .ConnectAsync(versionInfo.WebSocketDebuggerUrl, cancellationToken)
                .ConfigureAwait(false);

            var overrides = BuildOverrides(request, effectiveProxy, effectiveVpn, fingerprint, engineType, request.BrowserCore, versionInfo);
            if (overrides is not null)
            {
                using var cmdCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cmdCts.CancelAfter(_options.CdpCommandTimeout);
                await cdpClient.ApplyEmulationOverridesAsync(overrides, cmdCts.Token).ConfigureAwait(false);
            }

            if (resourceLimits.HasAnyBlockedUrls)
            {
                using var netCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                netCts.CancelAfter(_options.CdpCommandTimeout);
                await cdpClient.ApplyBlockedUrlsAsync(resourceLimits.BuildBlockedUrlPatterns(), netCts.Token).ConfigureAwait(false);
            }

            var session = new BrowserLaunchSession(
                profileId: profileId,
                engineType: engineType,
                networkMode: effectiveNetworkMode,
                processHandle: processHandle,
                remoteDebuggingPort: debugPort,
                webSocketDebuggerUrl: versionInfo.WebSocketDebuggerUrl,
                proxySession: proxySession,
                vpnSession: vpnSession,
                vpnTunnelManager: _vpnTunnelManager,
                cdpClient: cdpClient,
                userDataDir: userDataDir,
                onCleanupAsync: (s, exitCode, stoppedAt, wasRequestedStop) =>
                    FinalizeSessionAsync(s.ProfileId, debugPort, s.ProcessId, exitCode, stoppedAt, wasRequestedStop));

            if (!_sessions.TryAdd(profileId, session))
            {
                await session.StopAsync(CancellationToken.None).ConfigureAwait(false);
                throw new InvalidOperationException($"Profile '{profileId}' is already running.");
            }

            await TryMarkProfileRunningAsync(session).ConfigureAwait(false);
            session.AttachExitMonitor();
            if (resourceLimits.AutoPurgeEnabled && resourceLimits.AutoPurgeIntervalSeconds > 0)
            {
                session.StartAutoPurgeTimer(
                    TimeSpan.FromSeconds(resourceLimits.AutoPurgeIntervalSeconds),
                    ct => PurgeSessionMemoryAsync(session, ct));
            }
            return session;
        }
        catch
        {
            if (cdpClient is not null)
            {
                try { await cdpClient.CloseAsync(CancellationToken.None).ConfigureAwait(false); } catch { }
            }

            if (processHandle is not null)
            {
                try { await processHandle.StopAsync(CancellationToken.None).ConfigureAwait(false); } catch { }
            }

            if (proxySession is not null)
            {
                try { await proxySession.StopAsync(CancellationToken.None).ConfigureAwait(false); } catch { }
            }

            if (vpnSession is not null && _vpnTunnelManager is not null)
            {
                try { await _vpnTunnelManager.StopTunnelAsync(vpnSession.TunnelId, CancellationToken.None).ConfigureAwait(false); } catch { }
            }

            _portAllocator.Release(debugPort);
            throw;
        }
    }

    public async Task<bool> StopAsync(Guid profileId, CancellationToken cancellationToken = default)
    {
        if (!_sessions.TryGetValue(profileId, out var session))
        {
            return false;
        }

        await session.StopAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<bool> PurgeMemoryAsync(Guid profileId, CancellationToken cancellationToken = default)
    {
        if (!_sessions.TryGetValue(profileId, out var session) || !session.IsRunning)
        {
            return false;
        }

        await PurgeSessionMemoryAsync(session, cancellationToken).ConfigureAwait(false);
        return true;
    }

    private async Task PurgeSessionMemoryAsync(BrowserLaunchSession session, CancellationToken cancellationToken)
    {
        if (session.IsStopped || !session.IsRunning)
        {
            return;
        }

        try
        {
            await session.PurgeCdpMemoryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
        }

        if (_processManager is not null && session.ProcessId > 0)
        {
            try
            {
                await _processManager.TrimWorkingSetAsync(session.ProcessId, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
            }
        }
    }

    public async Task StopAllAsync(CancellationToken cancellationToken = default)
    {
        var snapshot = _sessions.Values.ToArray();
        await Task.WhenAll(snapshot.Select(s => s.StopAsync(cancellationToken))).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAllAsync(CancellationToken.None).ConfigureAwait(false);
        if (_ownsProcessManager && _processManager is not null)
        {
            await _processManager.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task TryMarkProfileRunningAsync(BrowserLaunchSession session)
    {
        if (_profileRepository is null)
        {
            return;
        }

        var gate = _statusGates.GetOrAdd(session.ProfileId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (session.IsStopped)
            {
                return;
            }

            var profile = await _profileRepository.GetByIdAsync(session.ProfileId).ConfigureAwait(false);
            if (profile is null)
            {
                return;
            }

            profile.Status = ProfileStatus.Running;
            profile.LastStartedAt = session.StartedAt;
            await _profileRepository.UpdateAsync(profile).ConfigureAwait(false);
        }
        catch
        {
            // Status persistence should not prevent launching when DB is unavailable transiently.
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task FinalizeSessionAsync(
        Guid profileId,
        int debugPort,
        int processId,
        int? exitCode,
        DateTimeOffset stoppedAt,
        bool wasRequestedStop)
    {
        _sessions.TryRemove(profileId, out _);
        _portAllocator.Release(debugPort);

        if (_profileRepository is not null)
        {
            var gate = _statusGates.GetOrAdd(profileId, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                var profile = await _profileRepository.GetByIdAsync(profileId).ConfigureAwait(false);
                if (profile is not null)
                {
                    profile.Status = ProfileStatus.Stopped;
                    profile.LastStoppedAt = stoppedAt;
                    await _profileRepository.UpdateAsync(profile).ConfigureAwait(false);
                }
            }
            catch
            {
                // Ensure exit cleanup event still fires even if the profile row was removed or DB closed.
            }
            finally
            {
                gate.Release();
            }
        }

        SessionStopped?.Invoke(
            this,
            new BrowserSessionStoppedEventArgs(profileId, processId, exitCode, stoppedAt, wasRequestedStop));
    }

    private static async Task<CdpVersionInfo> WaitForCdpOrProcessExitAsync(
        ICdpClient cdpClient,
        int debugPort,
        IBrowserProcessHandle processHandle,
        string executablePath,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        if (processHandle.HasExited)
        {
            await Task.Delay(120, cancellationToken).ConfigureAwait(false);
            throw new InvalidOperationException(BuildEarlyExitMessage(executablePath, processHandle));
        }

        using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var processExited = 0;

        void OnExited(object? sender, ManagedProcessExitedEventArgs e)
        {
            Interlocked.Exchange(ref processExited, 1);
            try { waitCts.Cancel(); } catch (ObjectDisposedException) { }
        }

        var managed = processHandle as IManagedProcessHandle;
        if (managed is not null)
        {
            managed.Exited += OnExited;
        }

        using var pollCts = CancellationTokenSource.CreateLinkedTokenSource(waitCts.Token);
        var pollTask = managed is null
            ? Task.Run(async () =>
            {
                while (!pollCts.IsCancellationRequested)
                {
                    if (processHandle.HasExited)
                    {
                        Interlocked.Exchange(ref processExited, 1);
                        try { waitCts.Cancel(); } catch (ObjectDisposedException) { }
                        return;
                    }

                    try
                    {
                        await Task.Delay(100, pollCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                }
            }, CancellationToken.None)
            : Task.CompletedTask;

        try
        {
            if (processHandle.HasExited)
            {
                Interlocked.Exchange(ref processExited, 1);
                throw new OperationCanceledException(waitCts.Token);
            }

            return await cdpClient
                .WaitForEndpointAsync(debugPort, timeout, waitCts.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (
            !cancellationToken.IsCancellationRequested &&
            (Volatile.Read(ref processExited) != 0 || processHandle.HasExited))
        {
            // Give async stderr reader a brief moment to capture the final crash line.
            if (string.IsNullOrWhiteSpace(processHandle.StandardErrorTail))
            {
                await Task.Delay(150, cancellationToken).ConfigureAwait(false);
            }

            throw new InvalidOperationException(BuildEarlyExitMessage(executablePath, processHandle));
        }
        finally
        {
            if (managed is not null)
            {
                managed.Exited -= OnExited;
            }

            pollCts.Cancel();
            try { await pollTask.ConfigureAwait(false); } catch { }
        }
    }

    private static void EnsureNotSystemBrowserConfigDir(string fullUserDataDir)
    {
        var normalized = fullUserDataDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(home))
        {
            return;
        }

        string[] forbidden =
        [
            Path.Combine(home, ".config", "google-chrome"),
            Path.Combine(home, ".config", "chromium"),
            Path.Combine(home, ".config", "BraveSoftware", "Brave-Browser"),
            Path.Combine(home, ".config", "microsoft-edge"),
            Path.Combine(home, ".config", "coccoc-browser"),
        ];

        foreach (var sysDir in forbidden)
        {
            var fullSys = Path.GetFullPath(sysDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(normalized, fullSys, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Refusing to launch profile using shared system browser config directory: '{fullUserDataDir}'.");
            }
        }
    }

    private static bool ShouldAutoDisableSandboxOnLinux(string executablePath, BrowserCore core)
    {
        if (!OperatingSystem.IsLinux())
        {
            return false;
        }

        if (core.IsSystemBrowser)
        {
            return false;
        }

        var hasRootSuidSandbox = HasRootSuidSandboxSibling(executablePath);
        return ChromiumArgumentBuilder.ShouldAutoDisableSandboxOnLinux(
            isLinux: true,
            isSystemBrowser: core.IsSystemBrowser,
            hasRootSuidSandbox: hasRootSuidSandbox);
    }

    private static bool HasRootSuidSandboxSibling(string executablePath)
    {
        if (!OperatingSystem.IsLinux())
        {
            return false;
        }

        var dir = Path.GetDirectoryName(executablePath);
        if (string.IsNullOrWhiteSpace(dir))
        {
            return false;
        }

        foreach (var sandboxName in new[] { "chrome-sandbox", "chrome_sandbox" })
        {
            var sandboxPath = Path.Combine(dir, sandboxName);
            if (!File.Exists(sandboxPath))
            {
                continue;
            }

            try
            {
                var mode = File.GetUnixFileMode(sandboxPath);
                const UnixFileMode requiredMode = UnixFileMode.SetUser | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
                if ((mode & requiredMode) != requiredMode)
                {
                    return false;
                }

                // Confirm owner is root (uid 0) when checking real SUID bit.
                using var proc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "stat",
                    ArgumentList = { "-c", "%u", sandboxPath },
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true,
                });
                if (proc is not null)
                {
                    var uidText = proc.StandardOutput.ReadToEnd().Trim();
                    proc.WaitForExit(1500);
                    return string.Equals(uidText, "0", StringComparison.Ordinal);
                }
            }
            catch
            {
                return false;
            }
        }

        return false;
    }

    private static string BuildEarlyExitMessage(string executablePath, IBrowserProcessHandle processHandle)
    {
        var exitText = processHandle.ExitCode.HasValue
            ? $"mã thoát {processHandle.ExitCode.Value}"
            : "không rõ mã thoát";
        var stderr = processHandle.StandardErrorTail;
        var hint = string.Empty;

        if (!string.IsNullOrWhiteSpace(stderr))
        {
            if (stderr.Contains("error while loading shared libraries", StringComparison.OrdinalIgnoreCase))
            {
                hint = " Gợi ý: thiếu thư viện runtime của Chromium. Nếu chạy trong Docker, hãy rebuild image mới (docker compose --profile gui build desktop).";
            }
            else if (stderr.Contains("No usable sandbox", StringComparison.OrdinalIgnoreCase) ||
                     stderr.Contains("setuid sandbox", StringComparison.OrdinalIgnoreCase) ||
                     stderr.Contains("Running as root without --no-sandbox", StringComparison.OrdinalIgnoreCase) ||
                     stderr.Contains("Failed to move to new namespace", StringComparison.OrdinalIgnoreCase))
            {
                hint = " Gợi ý: môi trường container chặn sandbox của Chromium. Hãy bật MP_DISABLE_CHROMIUM_SANDBOX=1.";
            }
        }

        var detail = string.IsNullOrWhiteSpace(stderr)
            ? string.Empty
            : $" Chi tiết: {stderr}";

        return $"Trình duyệt '{Path.GetFileName(executablePath)}' đã thoát sớm trước khi mở cổng CDP ({exitText}).{hint}{detail}";
    }

    private static FingerprintProfile? ResolveFingerprint(BrowserLaunchRequest request)
    {
        if (request.Fingerprint is not null)
        {
            return request.Fingerprint;
        }

        var json = request.Profile.FingerprintJson;
        if (string.IsNullOrWhiteSpace(json) || string.Equals(json.Trim(), "{}", StringComparison.Ordinal))
        {
            return null;
        }

        return FingerprintProfile.FromJson(json);
    }

    private async Task<bool> IsKillSwitchEnabledAsync(CancellationToken cancellationToken)
    {
        if (_settingsRepository is null)
        {
            return true;
        }

        try
        {
            var raw = await _settingsRepository
                .GetAsync(ProxySafetySettings.KillSwitchEnabledSettingKey, cancellationToken)
                .ConfigureAwait(false);
            return !string.Equals(raw, "false", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return true;
        }
    }

    private async Task TryUpdateProxyAsync(ProxyServer proxy)
    {
        if (_proxyRepository is null || proxy.Id == Guid.Empty)
        {
            return;
        }

        try
        {
            await _proxyRepository.UpdateAsync(proxy, CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort metadata sync; never alter kill-switch decision.
        }
    }

    private static ProxyServer CloneProxy(ProxyServer source) => new()
    {
        Id = source.Id,
        Name = source.Name,
        ProxyType = source.ProxyType,
        Host = source.Host,
        Port = source.Port,
        Username = source.Username,
        Password = source.Password,
        CountryCode = source.CountryCode,
        Timezone = source.Timezone,
        Locale = source.Locale,
        LastIp = source.LastIp,
        LatencyMs = source.LatencyMs,
        Status = source.Status,
        LastCheckedAt = source.LastCheckedAt,
        RotateIpUrl = source.RotateIpUrl,
        LastRotatedAtUtc = source.LastRotatedAtUtc,
        CreatedAt = source.CreatedAt,
        UpdatedAt = source.UpdatedAt,
    };

    private static void ApplyCheckResult(ProxyServer proxy, ProxyCheckResult checkResult, DateTimeOffset? rotatedAtUtc)
    {
        proxy.Status = ProxyStatus.Online;
        proxy.LatencyMs = checkResult.LatencyMs;
        proxy.LastCheckedAt = checkResult.CheckedAt;
        if (!string.IsNullOrWhiteSpace(checkResult.ExitIp))
        {
            proxy.LastIp = checkResult.ExitIp;
        }

        if (!string.IsNullOrWhiteSpace(checkResult.CountryCode))
        {
            proxy.CountryCode = checkResult.CountryCode;
        }

        if (!string.IsNullOrWhiteSpace(checkResult.Timezone))
        {
            proxy.Timezone = checkResult.Timezone;
        }

        if (!string.IsNullOrWhiteSpace(checkResult.Locale))
        {
            proxy.Locale = checkResult.Locale;
        }

        if (rotatedAtUtc.HasValue)
        {
            proxy.LastRotatedAtUtc = rotatedAtUtc;
        }
    }

    private async Task TryUpdateVpnAsync(VpnProfile vpn)
    {
        if (_vpnProfileRepository is null || vpn.Id == Guid.Empty)
        {
            return;
        }

        try
        {
            await _vpnProfileRepository.UpdateAsync(vpn, CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort metadata sync; never alter kill-switch decision.
        }
    }

    private static VpnProfile CloneVpnProfile(VpnProfile source) => new()
    {
        Id = source.Id,
        Name = source.Name,
        Protocol = source.Protocol,
        RawConfigOrUri = source.RawConfigOrUri,
        ServerAddress = source.ServerAddress,
        ServerPort = source.ServerPort,
        CountryCode = source.CountryCode,
        Timezone = source.Timezone,
        Locale = source.Locale,
        LastCheckedIp = source.LastCheckedIp,
        LatencyMs = source.LatencyMs,
        Status = source.Status,
        Notes = source.Notes,
        CreatedAtUtc = source.CreatedAtUtc,
        UpdatedAtUtc = source.UpdatedAtUtc,
    };

    private static void ApplyVpnCheckResult(VpnProfile vpn, VpnCheckResult checkResult)
    {
        vpn.Status = VpnStatus.Live;
        vpn.LatencyMs = checkResult.LatencyMs;
        if (!string.IsNullOrWhiteSpace(checkResult.ExitIp))
        {
            vpn.LastCheckedIp = checkResult.ExitIp;
        }

        if (!string.IsNullOrWhiteSpace(checkResult.CountryCode))
        {
            vpn.CountryCode = checkResult.CountryCode;
        }

        if (!string.IsNullOrWhiteSpace(checkResult.Timezone))
        {
            vpn.Timezone = checkResult.Timezone;
        }

        if (!string.IsNullOrWhiteSpace(checkResult.Locale))
        {
            vpn.Locale = checkResult.Locale;
        }
    }

    private static CdpEmulationOverrides? BuildOverrides(
        BrowserLaunchRequest request,
        ProxyServer? effectiveProxy,
        VpnProfile? effectiveVpn,
        FingerprintProfile? fp,
        BrowserEngineType engineType,
        BrowserCore browserCore,
        CdpVersionInfo? versionInfo)
    {
        var hasProxy = effectiveProxy is not null && effectiveProxy.ProxyType != ProxyType.Direct;
        var hasVpn = effectiveVpn is not null;
        var networkTimezone = hasVpn
            ? effectiveVpn!.Timezone
            : hasProxy
                ? effectiveProxy!.Timezone
                : null;
        var networkLocale = hasVpn
            ? TimezoneLocaleHelper.FirstNonEmptyNonAuto(
                effectiveVpn!.Locale,
                CountryToLocaleMapper.Resolve(effectiveVpn.CountryCode))
            : hasProxy
                ? TimezoneLocaleHelper.FirstNonEmptyNonAuto(
                    effectiveProxy!.Locale,
                    CountryToLocaleMapper.Resolve(effectiveProxy.CountryCode))
                : null;

        var timezone = TimezoneLocaleHelper.FirstNonEmptyNonAuto(request.TimezoneOverride, networkTimezone, fp?.Timezone);
        var locale = TimezoneLocaleHelper.FirstNonEmptyNonAuto(request.LocaleOverride, networkLocale, fp?.Locale);
        var isSystemBrowser = engineType != BrowserEngineType.PortableChromium;

        var applyUaOverride = isSystemBrowser && ShouldApplySystemUserAgentOverride(fp, browserCore, versionInfo);
        var userAgent = applyUaOverride ? fp!.UserAgent : null;
        var acceptLanguage = applyUaOverride ? fp!.AcceptLanguage : null;
        var platform = applyUaOverride ? fp!.NavigatorPlatform : null;

        if (timezone is null && locale is null && request.GeolocationOverride is null && userAgent is null)
        {
            return null;
        }

        return new CdpEmulationOverrides(
            TimezoneId: timezone,
            Locale: locale,
            Geolocation: request.GeolocationOverride,
            UserAgent: userAgent,
            AcceptLanguage: acceptLanguage,
            Platform: platform,
            FingerprintForMetadata: applyUaOverride ? fp : null);
    }

    private static bool ShouldApplySystemUserAgentOverride(
        FingerprintProfile? fp,
        BrowserCore browserCore,
        CdpVersionInfo? versionInfo)
    {
        if (fp is null || string.IsNullOrWhiteSpace(fp.UserAgent))
        {
            return false;
        }

        var fpMajor = ExtractChromeMajorVersion(fp.UserAgent)
            ?? (fp.BrowserMajorVersion > 0 ? fp.BrowserMajorVersion : null);
        var realVersion = BrowserVersionParser.Parse(versionInfo?.Browser)
            ?? BrowserVersionParser.Parse(browserCore.Version);
        var realMajor = ExtractMajorVersion(realVersion);

        if (!fpMajor.HasValue || !realMajor.HasValue)
        {
            return false;
        }

        return fpMajor.Value == realMajor.Value;
    }

    private static int? ExtractChromeMajorVersion(string userAgent)
    {
        const string marker = "Chrome/";
        var idx = userAgent.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
        {
            return null;
        }

        var start = idx + marker.Length;
        var end = start;
        while (end < userAgent.Length && char.IsAsciiDigit(userAgent[end]))
        {
            end++;
        }

        return end > start && int.TryParse(userAgent.AsSpan(start, end - start), out var major) && major > 0
            ? major
            : null;
    }

    private static int? ExtractMajorVersion(string? parsedVersion)
    {
        if (string.IsNullOrWhiteSpace(parsedVersion))
        {
            return null;
        }

        var dotIdx = parsedVersion.IndexOf('.');
        var span = dotIdx > 0 ? parsedVersion.AsSpan(0, dotIdx) : parsedVersion.AsSpan();
        return int.TryParse(span, out var major) && major > 0 ? major : null;
    }

    private sealed class BrowserLaunchSession : IBrowserLaunchSession
    {
        private readonly IBrowserProcessHandle _processHandle;
        private readonly IProxyBridgeSession? _proxySession;
        private readonly VpnTunnelSession? _vpnSession;
        private readonly IVpnTunnelManager? _vpnTunnelManager;
        private readonly ICdpClient _cdpClient;
        private readonly Func<BrowserLaunchSession, int?, DateTimeOffset, bool, Task> _onCleanupAsync;
        private CancellationTokenSource? _autoPurgeCts;
        private int _stopped;
        private int _exitAttached;

        public BrowserLaunchSession(
            Guid profileId,
            BrowserEngineType engineType,
            ProfileNetworkMode networkMode,
            IBrowserProcessHandle processHandle,
            int remoteDebuggingPort,
            string webSocketDebuggerUrl,
            IProxyBridgeSession? proxySession,
            VpnTunnelSession? vpnSession,
            IVpnTunnelManager? vpnTunnelManager,
            ICdpClient cdpClient,
            string userDataDir,
            Func<BrowserLaunchSession, int?, DateTimeOffset, bool, Task> onCleanupAsync)
        {
            ProfileId = profileId;
            EngineType = engineType;
            NetworkMode = networkMode;
            _processHandle = processHandle;
            RemoteDebuggingPort = remoteDebuggingPort;
            WebSocketDebuggerUrl = webSocketDebuggerUrl;
            _proxySession = proxySession;
            _vpnSession = vpnSession;
            _vpnTunnelManager = vpnTunnelManager;
            _cdpClient = cdpClient;
            UserDataDir = userDataDir;
            _onCleanupAsync = onCleanupAsync;
            ProcessId = processHandle.ProcessId;
            LocalProxyPort = proxySession?.LocalPort;
            VpnLocalPort = vpnSession?.LocalPort;
            StartedAt = DateTimeOffset.UtcNow;
        }

        public Guid ProfileId { get; }
        public BrowserEngineType EngineType { get; }
        public ProfileNetworkMode NetworkMode { get; }
        public int ProcessId { get; }
        public int RemoteDebuggingPort { get; }
        public string WebSocketDebuggerUrl { get; }
        public int? LocalProxyPort { get; }
        public int? VpnLocalPort { get; }
        public string UserDataDir { get; }
        public DateTimeOffset StartedAt { get; }
        public bool IsStopped => Volatile.Read(ref _stopped) != 0;
        public bool IsRunning => !IsStopped && !_processHandle.HasExited;

        public Task<int> PurgeCdpMemoryAsync(CancellationToken cancellationToken) =>
            IsRunning ? _cdpClient.PurgeMemoryAsync(cancellationToken) : Task.FromResult(0);

        public void StartAutoPurgeTimer(TimeSpan interval, Func<CancellationToken, Task> purgeAction)
        {
            if (interval <= TimeSpan.Zero || IsStopped)
            {
                return;
            }

            var cts = new CancellationTokenSource();
            var prev = Interlocked.Exchange(ref _autoPurgeCts, cts);
            prev?.Cancel();
            prev?.Dispose();

            _ = Task.Run(async () =>
            {
                using var timer = new PeriodicTimer(interval);
                try
                {
                    while (!cts.IsCancellationRequested &&
                           await timer.WaitForNextTickAsync(cts.Token).ConfigureAwait(false))
                    {
                        if (IsStopped || !IsRunning)
                        {
                            break;
                        }

                        try
                        {
                            await purgeAction(cts.Token).ConfigureAwait(false);
                        }
                        catch
                        {
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                }
            }, CancellationToken.None);
        }

        public void AttachExitMonitor()
        {
            if (_processHandle is not IManagedProcessHandle managed)
            {
                return;
            }

            if (Interlocked.Exchange(ref _exitAttached, 1) != 0)
            {
                return;
            }

            managed.Exited += OnManagedProcessExited;
            if (managed.HasExited)
            {
                var exitCode = managed.ExitCode;
                var exitedAt = managed.ExitedAt ?? DateTimeOffset.UtcNow;
                var wasRequested = managed.WasStopRequested;
                _ = Task.Run(() => StopInternalAsync(exitCode, exitedAt, wasRequested, CancellationToken.None));
            }
        }

        public Task StopAsync(CancellationToken cancellationToken = default)
        {
            var exitCode = _processHandle is IManagedProcessHandle managed ? managed.ExitCode : null;
            return StopInternalAsync(exitCode, DateTimeOffset.UtcNow, wasRequestedStop: true, cancellationToken);
        }

        public ValueTask DisposeAsync() => new(StopAsync(CancellationToken.None));

        private void OnManagedProcessExited(object? sender, ManagedProcessExitedEventArgs e)
        {
            _ = Task.Run(() => StopInternalAsync(
                e.ExitCode,
                e.ExitedAt,
                e.WasRequestedStop,
                CancellationToken.None));
        }

        private async Task StopInternalAsync(
            int? exitCode,
            DateTimeOffset stoppedAt,
            bool wasRequestedStop,
            CancellationToken cancellationToken)
        {
            if (Interlocked.Exchange(ref _stopped, 1) != 0)
            {
                return;
            }

            var purgeCts = Interlocked.Exchange(ref _autoPurgeCts, null);
            if (purgeCts is not null)
            {
                try { purgeCts.Cancel(); } catch { }
                purgeCts.Dispose();
            }

            if (_processHandle is IManagedProcessHandle managed)
            {
                managed.Exited -= OnManagedProcessExited;
            }

            try
            {
                try { await _cdpClient.CloseAsync(cancellationToken).ConfigureAwait(false); } catch { }
                try { await _processHandle.StopAsync(cancellationToken).ConfigureAwait(false); } catch { }
                if (_proxySession is not null)
                {
                    try { await _proxySession.StopAsync(cancellationToken).ConfigureAwait(false); } catch { }
                }

                if (_vpnSession is not null && _vpnTunnelManager is not null)
                {
                    try { await _vpnTunnelManager.StopTunnelAsync(_vpnSession.TunnelId, cancellationToken).ConfigureAwait(false); } catch { }
                }

                if (_processHandle is IManagedProcessHandle afterStop && exitCode is null)
                {
                    exitCode = afterStop.ExitCode;
                }
            }
            finally
            {
                await _onCleanupAsync(this, exitCode, stoppedAt, wasRequestedStop).ConfigureAwait(false);
            }
        }
    }
}
