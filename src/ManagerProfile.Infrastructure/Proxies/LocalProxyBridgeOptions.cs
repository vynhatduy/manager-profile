using System.Net.Security;

namespace ManagerProfile.Infrastructure.Proxies;

public sealed class LocalProxyBridgeOptions
{
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(15);
    public TimeSpan HandshakeTimeout { get; init; } = TimeSpan.FromSeconds(15);
    public int MaxHeaderBytes { get; init; } = 64 * 1024;
    public int RelayBufferSize { get; init; } = 64 * 1024;

    /// <summary>
    /// Optional TLS certificate validation callback for upstream HTTPS proxies (defaults to strict OS validation).
    /// </summary>
    public RemoteCertificateValidationCallback? UpstreamCertificateValidationCallback { get; init; }
}
