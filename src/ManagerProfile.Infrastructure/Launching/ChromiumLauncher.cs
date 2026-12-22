using System.Collections.Concurrent;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Platform.Browsers;

namespace ManagerProfile.Infrastructure.Launching;

public sealed class ChromiumLauncher : IBrowserLauncher
{
    private readonly ILocalProxyBridge _proxyBridge;
    private readonly IChromiumArgumentBuilder _argumentBuilder;
    private readonly DebugPortAllocator _portAllocator;
    private readonly Func<ICdpClient> _cdpClientFactory;
    private readonly IBrowserProcessStarter _processStarter;
    private readonly IFileSystemProbe _fileSystemProbe;
    private readonly ChromiumLauncherOptions _options;
    private readonly ConcurrentDictionary<Guid, BrowserLaunchSession> _sessions = new();

    public ChromiumLauncher(
        ILocalProxyBridge proxyBridge,
        IChromiumArgumentBuilder? argumentBuilder = null,
        DebugPortAllocator? portAllocator = null,
        Func<ICdpClient>? cdpClientFactory = null,
        IBrowserProcessStarter? processStarter = null,
        IFileSystemProbe? fileSystemProbe = null,
        ChromiumLauncherOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(proxyBridge);

        _proxyBridge = proxyBridge;
        _argumentBuilder = argumentBuilder ?? new ChromiumArgumentBuilder();
        _portAllocator = portAllocator ?? new DebugPortAllocator();
        _cdpClientFactory = cdpClientFactory ?? (() => new CdpClient());
        _processStarter = processStarter ?? new SystemBrowserProcessStarter();
        _fileSystemProbe = fileSystemProbe ?? new SystemFileSystemProbe();
        _options = options ?? new ChromiumLauncherOptions();
    }

    public IReadOnlyList<IBrowserLaunchSession> ActiveSessions => _sessions.Values.Cast<IBrowserLaunchSession>().ToArray();

    public IBrowserLaunchSession? GetSession(Guid profileId) =>
        _sessions.TryGetValue(profileId, out var session) ? session : null;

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

        var userDataDir = string.IsNullOrWhiteSpace(request.UserDataDirOverride)
            ? request.Profile.UserDataDir
            : request.UserDataDirOverride.Trim();
        if (string.IsNullOrWhiteSpace(userDataDir))
        {
            throw new ArgumentException("UserDataDir cannot be empty.", nameof(request));
        }

        var engineType = request.BrowserCore.EngineType;
        if (engineType == BrowserEngineType.PortableChromium)
        {
            _fileSystemProbe.EnsureExecutable(executablePath);
        }

        var fingerprint = ResolveFingerprint(request);
        var debugPort = _portAllocator.Allocate();
        IProxyBridgeSession? proxySession = null;
        IBrowserProcessHandle? processHandle = null;
        ICdpClient? cdpClient = null;

        try
        {
            if (request.Proxy is not null && request.Proxy.ProxyType != ProxyType.Direct)
            {
                proxySession = await _proxyBridge.StartAsync(request.Proxy, cancellationToken).ConfigureAwait(false);
            }

            var args = _argumentBuilder.Build(new ChromiumArgumentContext
            {
                EngineType = engineType,
                UserDataDir = userDataDir,
                RemoteDebuggingPort = debugPort,
                LocalProxyPort = proxySession?.LocalPort,
                Fingerprint = fingerprint,
                ExtensionPaths = request.ExtensionPaths,
                WindowBounds = request.WindowBounds,
                Headless = request.Headless,
                DisableBraveShieldsAndRewards = request.DisableBraveShieldsAndRewards,
                StartUrl = string.IsNullOrWhiteSpace(request.StartUrl) ? request.Profile.StartupUrl : request.StartUrl,
                ExtraArguments = request.ExtraArguments,
            });

            processHandle = _processStarter.Start(executablePath, args);
            cdpClient = _cdpClientFactory();

            var versionInfo = await cdpClient
                .WaitForEndpointAsync(debugPort, _options.CdpReadyTimeout, cancellationToken)
                .ConfigureAwait(false);

            await cdpClient
                .ConnectAsync(versionInfo.WebSocketDebuggerUrl, cancellationToken)
                .ConfigureAwait(false);

            var overrides = BuildOverrides(request, fingerprint, engineType);
            if (overrides is not null)
            {
                using var cmdCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cmdCts.CancelAfter(_options.CdpCommandTimeout);
                await cdpClient.ApplyEmulationOverridesAsync(overrides, cmdCts.Token).ConfigureAwait(false);
            }

            var session = new BrowserLaunchSession(
                profileId: profileId,
                engineType: engineType,
                processHandle: processHandle,
                remoteDebuggingPort: debugPort,
                webSocketDebuggerUrl: versionInfo.WebSocketDebuggerUrl,
                proxySession: proxySession,
                cdpClient: cdpClient,
                userDataDir: userDataDir,
                onStopped: id =>
                {
                    _sessions.TryRemove(id, out _);
                    _portAllocator.Release(debugPort);
                });

            if (!_sessions.TryAdd(profileId, session))
            {
                await session.StopAsync(CancellationToken.None).ConfigureAwait(false);
                throw new InvalidOperationException($"Profile '{profileId}' is already running.");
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

    public async ValueTask DisposeAsync()
    {
        var snapshot = _sessions.Values.ToArray();
        await Task.WhenAll(snapshot.Select(s => s.StopAsync(CancellationToken.None))).ConfigureAwait(false);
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

    private static CdpEmulationOverrides? BuildOverrides(
        BrowserLaunchRequest request,
        FingerprintProfile? fp,
        BrowserEngineType engineType)
    {
        var timezone = FirstNonEmpty(request.TimezoneOverride, request.Proxy?.Timezone, fp?.Timezone);
        var locale = FirstNonEmpty(request.LocaleOverride, request.Proxy?.Locale, fp?.Locale);
        var isSystemBrowser = engineType != BrowserEngineType.PortableChromium;

        var userAgent = isSystemBrowser ? fp?.UserAgent : null;
        var acceptLanguage = isSystemBrowser ? fp?.AcceptLanguage : null;
        var platform = isSystemBrowser ? fp?.NavigatorPlatform : null;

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
            FingerprintForMetadata: isSystemBrowser ? fp : null);
    }

    private static string? FirstNonEmpty(params string?[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }

        return null;
    }

    private sealed class BrowserLaunchSession : IBrowserLaunchSession
    {
        private readonly IBrowserProcessHandle _processHandle;
        private readonly IProxyBridgeSession? _proxySession;
        private readonly ICdpClient _cdpClient;
        private readonly Action<Guid> _onStopped;
        private int _stopped;

        public BrowserLaunchSession(
            Guid profileId,
            BrowserEngineType engineType,
            IBrowserProcessHandle processHandle,
            int remoteDebuggingPort,
            string webSocketDebuggerUrl,
            IProxyBridgeSession? proxySession,
            ICdpClient cdpClient,
            string userDataDir,
            Action<Guid> onStopped)
        {
            ProfileId = profileId;
            EngineType = engineType;
            _processHandle = processHandle;
            RemoteDebuggingPort = remoteDebuggingPort;
            WebSocketDebuggerUrl = webSocketDebuggerUrl;
            _proxySession = proxySession;
            _cdpClient = cdpClient;
            UserDataDir = userDataDir;
            _onStopped = onStopped;
            ProcessId = processHandle.ProcessId;
            LocalProxyPort = proxySession?.LocalPort;
            StartedAt = DateTimeOffset.UtcNow;
        }

        public Guid ProfileId { get; }
        public BrowserEngineType EngineType { get; }
        public int ProcessId { get; }
        public int RemoteDebuggingPort { get; }
        public string WebSocketDebuggerUrl { get; }
        public int? LocalProxyPort { get; }
        public string UserDataDir { get; }
        public DateTimeOffset StartedAt { get; }
        public bool IsRunning => Volatile.Read(ref _stopped) == 0 && !_processHandle.HasExited;

        public async Task StopAsync(CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _stopped, 1) != 0)
            {
                return;
            }

            try
            {
                try { await _cdpClient.CloseAsync(cancellationToken).ConfigureAwait(false); } catch { }
                try { await _processHandle.StopAsync(cancellationToken).ConfigureAwait(false); } catch { }
                if (_proxySession is not null)
                {
                    try { await _proxySession.StopAsync(cancellationToken).ConfigureAwait(false); } catch { }
                }
            }
            finally
            {
                _onStopped(ProfileId);
            }
        }

        public ValueTask DisposeAsync() => new(StopAsync(CancellationToken.None));
    }
}
