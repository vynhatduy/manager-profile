using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Interfaces;

public interface ILocalProxyBridge : IAsyncDisposable
{
    int ActiveSessionCount { get; }
    Task<IProxyBridgeSession> StartAsync(ProxyServer upstreamProxy, CancellationToken cancellationToken = default);
    Task StopAllAsync(CancellationToken cancellationToken = default);
}
