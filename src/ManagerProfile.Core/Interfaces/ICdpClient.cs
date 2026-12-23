using System.Text.Json;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Interfaces;

public interface ICdpClient : IAsyncDisposable
{
    bool IsConnected { get; }
    Task<CdpVersionInfo> WaitForEndpointAsync(int remoteDebuggingPort, TimeSpan timeout, CancellationToken cancellationToken = default);
    Task ConnectAsync(string webSocketDebuggerUrl, CancellationToken cancellationToken = default);
    Task<JsonElement> SendCommandAsync(string method, object? parameters = null, CancellationToken cancellationToken = default);
    Task ApplyEmulationOverridesAsync(CdpEmulationOverrides overrides, CancellationToken cancellationToken = default);
    Task ApplyBlockedUrlsAsync(IReadOnlyList<string> urlPatterns, CancellationToken cancellationToken = default);
    Task<int> PurgeMemoryAsync(CancellationToken cancellationToken = default) => Task.FromResult(0);
    Task CloseAsync(CancellationToken cancellationToken = default);
}
