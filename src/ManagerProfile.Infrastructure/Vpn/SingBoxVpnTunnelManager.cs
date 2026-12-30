using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Vpn;
using ManagerProfile.Infrastructure.Launching;
using ManagerProfile.Platform.Processes;

namespace ManagerProfile.Infrastructure.Vpn;

public sealed class SingBoxVpnTunnelManager : IVpnTunnelManager
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly ISingBoxEngineManager _engineManager;
    private readonly ISingBoxConfigGenerator _configGenerator;
    private readonly DebugPortAllocator _portAllocator;
    private readonly IProcessManager? _processManager;
    private readonly bool _ownsProcessManager;
    private readonly IVpnProcessStarter? _processStarter;
    private readonly string _tempConfigDirectory;
    private readonly TimeSpan _readyTimeout;
    private readonly Func<int, CancellationToken, Task<bool>> _portReadinessProbe;
    private readonly ConcurrentDictionary<Guid, ActiveTunnelEntry> _tunnels = new();
    private int _disposed;

    public SingBoxVpnTunnelManager(
        ISingBoxEngineManager engineManager,
        ISingBoxConfigGenerator? configGenerator = null,
        DebugPortAllocator? portAllocator = null,
        IProcessManager? processManager = null,
        IVpnProcessStarter? processStarter = null,
        string? tempConfigDirectory = null,
        TimeSpan? readyTimeout = null,
        Func<int, CancellationToken, Task<bool>>? portReadinessProbe = null)
    {
        ArgumentNullException.ThrowIfNull(engineManager);

        _engineManager = engineManager;
        _configGenerator = configGenerator ?? new SingBoxConfigGenerator();
        _portAllocator = portAllocator ?? new DebugPortAllocator();
        _readyTimeout = readyTimeout ?? VpnSafetySettings.DefaultTunnelReadyTimeout;
        _portReadinessProbe = portReadinessProbe ?? DefaultTcpProbeAsync;

        if (processStarter is not null)
        {
            _processStarter = processStarter;
            _processManager = processManager;
            _ownsProcessManager = false;
        }
        else if (processManager is not null)
        {
            _processManager = processManager;
            _ownsProcessManager = false;
        }
        else
        {
            _processManager = ProcessManagerFactory.Create();
            _ownsProcessManager = true;
        }

        if (string.IsNullOrWhiteSpace(tempConfigDirectory))
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(localAppData))
            {
                localAppData = AppContext.BaseDirectory;
            }

            _tempConfigDirectory = Path.GetFullPath(Path.Combine(localAppData, "ManagerProfile", "vpn-runtime"));
        }
        else
        {
            _tempConfigDirectory = Path.GetFullPath(tempConfigDirectory);
        }
    }

    public IReadOnlyList<VpnTunnelSession> ActiveTunnels =>
        _tunnels.Values.Select(e => e.Session).ToArray();

    public VpnTunnelSession? GetTunnel(Guid tunnelId) =>
        _tunnels.TryGetValue(tunnelId, out var entry) ? entry.Session : null;

    public Task<VpnTunnelSession> StartTunnelAsync(
        VpnProfile vpnProfile,
        CancellationToken cancellationToken = default) =>
        StartTunnelAsync(vpnProfile, "127.0.0.1", cancellationToken);

    public async Task<VpnTunnelSession> StartTunnelAsync(
        VpnProfile vpnProfile,
        string listenAddress,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(vpnProfile);

        var normalizedListen = string.IsNullOrWhiteSpace(listenAddress) ? "127.0.0.1" : listenAddress.Trim();
        if (!IPAddress.TryParse(normalizedListen, out _))
        {
            throw new ArgumentException($"Địa chỉ listen sing-box không hợp lệ: '{listenAddress}'.", nameof(listenAddress));
        }

        var status = await _engineManager.GetStatusAsync(cancellationToken).ConfigureAwait(false);
        if (!status.IsReady || string.IsNullOrWhiteSpace(status.BinaryPath))
        {
            throw new VpnBinaryMissingException(status.Message);
        }

        var tunnelId = Guid.NewGuid();
        var localPort = _portAllocator.Allocate();
        var tempConfigPath = Path.Combine(_tempConfigDirectory, $"sb-{tunnelId:N}.json");
        IBrowserProcessHandle? processHandle = null;

        try
        {
            var configJson = _configGenerator.GenerateJson(vpnProfile, localPort, normalizedListen);
            EnsureProtectedDirectory(_tempConfigDirectory);
            WriteProtectedFile(tempConfigPath, configJson);

            string[] args = ["run", "-c", tempConfigPath];
            processHandle = _processStarter is not null
                ? _processStarter.Start(tunnelId, status.BinaryPath, args, _tempConfigDirectory)
                : _processManager!.Start(tunnelId, status.BinaryPath, args, _tempConfigDirectory);

            await WaitForTunnelPortReadyAsync(processHandle, normalizedListen, localPort, _readyTimeout, cancellationToken)
                .ConfigureAwait(false);

            var session = new VpnTunnelSession(
                TunnelId: tunnelId,
                VpnProfileId: vpnProfile.Id,
                LocalPort: localPort,
                ProcessId: processHandle.ProcessId,
                TempConfigPath: tempConfigPath,
                StartedAt: DateTimeOffset.UtcNow,
                ListenAddress: normalizedListen);

            var entry = new ActiveTunnelEntry(session, processHandle);
            if (!_tunnels.TryAdd(tunnelId, entry))
            {
                throw new InvalidOperationException($"VPN tunnel '{tunnelId}' đã tồn tại.");
            }

            return session;
        }
        catch
        {
            if (processHandle is not null)
            {
                try { await processHandle.StopAsync(CancellationToken.None).ConfigureAwait(false); } catch { }
                try { await processHandle.DisposeAsync().ConfigureAwait(false); } catch { }
            }

            TryDeleteFile(tempConfigPath);
            _portAllocator.Release(localPort);
            throw;
        }
    }

    public async Task<bool> StopTunnelAsync(Guid tunnelId, CancellationToken cancellationToken = default)
    {
        if (!_tunnels.TryRemove(tunnelId, out var entry))
        {
            return false;
        }

        try
        {
            try { await entry.ProcessHandle.StopAsync(cancellationToken).ConfigureAwait(false); } catch { }
            try { await entry.ProcessHandle.DisposeAsync().ConfigureAwait(false); } catch { }
        }
        finally
        {
            TryDeleteFile(entry.Session.TempConfigPath);
            _portAllocator.Release(entry.Session.LocalPort);
        }

        return true;
    }

    public async Task StopAllAsync(CancellationToken cancellationToken = default)
    {
        var ids = _tunnels.Keys.ToArray();
        await Task.WhenAll(ids.Select(id => StopTunnelAsync(id, cancellationToken))).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await StopAllAsync(CancellationToken.None).ConfigureAwait(false);
        if (_ownsProcessManager && _processManager is not null)
        {
            try { await _processManager.DisposeAsync().ConfigureAwait(false); } catch { }
        }
    }

    private async Task WaitForTunnelPortReadyAsync(
        IBrowserProcessHandle processHandle,
        string listenAddress,
        int localPort,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var probeHost = VpnNetworkLabelFormatter.ResolveProbeAddress(listenAddress);
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (processHandle.HasExited)
            {
                if (string.IsNullOrWhiteSpace(processHandle.StandardErrorTail))
                {
                    await Task.Delay(100, cancellationToken).ConfigureAwait(false);
                }

                var stderr = processHandle.StandardErrorTail;
                var detail = string.IsNullOrWhiteSpace(stderr)
                    ? $"mã thoát {processHandle.ExitCode?.ToString() ?? "không rõ"}"
                    : stderr.Trim();
                throw new VpnUnreachableException(
                    $"Tiến trình sing-box đã thoát sớm trước khi mở cổng {probeHost}:{localPort} ({detail}).");
            }

            var ready = string.Equals(probeHost, "127.0.0.1", StringComparison.Ordinal)
                ? await _portReadinessProbe(localPort, cancellationToken).ConfigureAwait(false)
                : await TcpProbeHostAsync(probeHost, localPort, cancellationToken).ConfigureAwait(false);
            if (ready)
            {
                return;
            }

            await Task.Delay(100, cancellationToken).ConfigureAwait(false);
        }

        throw new VpnUnreachableException(
            $"Hết thời gian chờ sing-box mở cổng cục bộ {probeHost}:{localPort} ({(int)Math.Ceiling(timeout.TotalSeconds)}s).");
    }

    private static Task<bool> DefaultTcpProbeAsync(int localPort, CancellationToken cancellationToken) =>
        TcpProbeHostAsync("127.0.0.1", localPort, cancellationToken);

    private static async Task<bool> TcpProbeHostAsync(string host, int localPort, CancellationToken cancellationToken)
    {
        try
        {
            using var client = new TcpClient();
            using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            attemptCts.CancelAfter(TimeSpan.FromMilliseconds(350));
            var ip = IPAddress.TryParse(host, out var parsed) ? parsed : IPAddress.Loopback;
            await client.ConnectAsync(ip, localPort, attemptCts.Token).ConfigureAwait(false);
            return client.Connected;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    private static void EnsureProtectedDirectory(string directoryPath)
    {
        Directory.CreateDirectory(directoryPath);
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            try
            {
                File.SetUnixFileMode(
                    directoryPath,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            catch
            {
            }
        }
    }

    private static void WriteProtectedFile(string filePath, string content)
    {
        var bytes = Utf8NoBom.GetBytes(content);
        using (var fs = new FileStream(filePath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            {
                File.SetUnixFileMode(filePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            fs.Write(bytes, 0, bytes.Length);
            fs.Flush(flushToDisk: true);
        }

        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            File.SetUnixFileMode(filePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }

    private sealed record ActiveTunnelEntry(VpnTunnelSession Session, IBrowserProcessHandle ProcessHandle);
}
