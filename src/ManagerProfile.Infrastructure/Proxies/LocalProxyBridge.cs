using System.Buffers;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Validation;

namespace ManagerProfile.Infrastructure.Proxies;

public sealed class LocalProxyBridge : ILocalProxyBridge
{
    private readonly LocalProxyBridgeOptions _options;
    private readonly ConcurrentDictionary<Guid, LocalProxyBridgeSession> _sessions = new();

    public LocalProxyBridge(LocalProxyBridgeOptions? options = null)
    {
        _options = options ?? new LocalProxyBridgeOptions();
    }

    public int ActiveSessionCount => _sessions.Count;

    public Task<IProxyBridgeSession> StartAsync(ProxyServer upstreamProxy, CancellationToken cancellationToken = default)
    {
        EntityValidator.ValidateProxy(upstreamProxy);
        cancellationToken.ThrowIfCancellationRequested();

        var session = new LocalProxyBridgeSession(upstreamProxy, _options, id => _sessions.TryRemove(id, out _));
        _sessions[session.SessionId] = session;
        session.Start();
        return Task.FromResult<IProxyBridgeSession>(session);
    }

    public async Task StopAllAsync(CancellationToken cancellationToken = default)
    {
        var snapshot = _sessions.Values.ToArray();
        await Task.WhenAll(snapshot.Select(s => s.StopAsync(cancellationToken))).ConfigureAwait(false);
    }

    public ValueTask DisposeAsync() => new(StopAllAsync());

    private sealed class LocalProxyBridgeSession : IProxyBridgeSession
    {
        private static readonly byte[] ConnectEstablishedBytes =
            Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\n");

        private readonly LocalProxyBridgeOptions _options;
        private readonly Action<Guid> _onStopped;
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly ConcurrentDictionary<long, ActiveConnection> _activeConnections = new();
        private long _nextConnectionId;
        private Task? _acceptLoopTask;
        private int _stopped;

        public LocalProxyBridgeSession(ProxyServer upstreamProxy, LocalProxyBridgeOptions options, Action<Guid> onStopped)
        {
            UpstreamProxy = upstreamProxy;
            _options = options;
            _onStopped = onStopped;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            LocalPort = ((IPEndPoint)_listener.LocalEndpoint).Port;
        }

        public Guid SessionId { get; } = Guid.NewGuid();
        public string LocalAddress => "127.0.0.1";
        public int LocalPort { get; }
        public string LocalProxyUrl => $"http://{LocalAddress}:{LocalPort}";
        public ProxyServer UpstreamProxy { get; }
        public bool IsRunning => Volatile.Read(ref _stopped) == 0;
        public int ActiveConnectionCount => _activeConnections.Count;

        public void Start()
        {
            _acceptLoopTask = Task.Run(() => AcceptLoopAsync(_cts.Token));
        }

        public async Task StopAsync(CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _stopped, 1) != 0)
            {
                return;
            }

            _onStopped(SessionId);

            try
            {
                _cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            try
            {
                _listener.Stop();
            }
            catch
            {
            }

            foreach (var entry in _activeConnections.Values)
            {
                entry.Abort();
            }

            if (_acceptLoopTask is not null)
            {
                try
                {
                    await _acceptLoopTask.WaitAsync(cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                }
            }

            var drainTasks = _activeConnections.Values.Select(c => c.Completion).ToArray();
            if (drainTasks.Length > 0)
            {
                try
                {
                    await Task.WhenAll(drainTasks).WaitAsync(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                }
            }

            _activeConnections.Clear();
            _cts.Dispose();
        }

        public ValueTask DisposeAsync() => new(StopAsync());

        private async Task AcceptLoopAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (SocketException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch
                {
                    continue;
                }

                client.NoDelay = true;
                var connId = Interlocked.Increment(ref _nextConnectionId);
                var connection = new ActiveConnection(client);
                _activeConnections[connId] = connection;
                connection.Completion = Task.Run(async () =>
                {
                    try
                    {
                        await HandleClientAsync(connection, cancellationToken).ConfigureAwait(false);
                    }
                    finally
                    {
                        connection.Abort();
                        _activeConnections.TryRemove(connId, out _);
                    }
                });
            }
        }

        private async Task HandleClientAsync(ActiveConnection connection, CancellationToken sessionToken)
        {
            using var handshakeCts = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
            handshakeCts.CancelAfter(_options.HandshakeTimeout);

            var clientStream = connection.Client.GetStream();
            HttpHeadResult? clientHead;
            ParsedHttpProxyRequest request;

            try
            {
                clientHead = await HttpProxyProtocolHelper
                    .ReadHttpHeadAsync(clientStream, _options.MaxHeaderBytes, handshakeCts.Token)
                    .ConfigureAwait(false);

                if (clientHead is null)
                {
                    return;
                }

                request = HttpProxyProtocolHelper.ParseRequest(clientHead.HeaderText);
            }
            catch (InvalidDataException ex)
            {
                await TryWriteErrorAsync(clientStream, 400, "Bad Request", ex.Message, "invalid_request", sessionToken).ConfigureAwait(false);
                return;
            }
            catch
            {
                return;
            }

            try
            {
                switch (UpstreamProxy.ProxyType)
                {
                    case ProxyType.Direct:
                        await HandleDirectAsync(connection, clientStream, request, clientHead.LeftoverBytes, handshakeCts.Token, sessionToken)
                            .ConfigureAwait(false);
                        break;

                    case ProxyType.Http:
                    case ProxyType.Https:
                        await HandleHttpOrHttpsUpstreamAsync(connection, clientStream, request, clientHead.LeftoverBytes, handshakeCts.Token, sessionToken)
                            .ConfigureAwait(false);
                        break;

                    case ProxyType.Socks5:
                        await HandleSocks5UpstreamAsync(connection, clientStream, request, clientHead.LeftoverBytes, handshakeCts.Token, sessionToken)
                            .ConfigureAwait(false);
                        break;

                    default:
                        await TryWriteErrorAsync(clientStream, 502, "Bad Gateway", "Unsupported upstream proxy type.", "unsupported_proxy_type", sessionToken)
                            .ConfigureAwait(false);
                        break;
                }
            }
            catch (UnauthorizedAccessException ex)
            {
                // Rewrite auth failures to 502 Bad Gateway (NO Proxy-Authenticate header) so Chromium never prompts the user.
                await TryWriteErrorAsync(clientStream, 502, "Bad Gateway", ex.Message, "upstream_auth_failed", sessionToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!sessionToken.IsCancellationRequested)
            {
                await TryWriteErrorAsync(clientStream, 504, "Gateway Timeout", "Upstream proxy timed out.", "upstream_timeout", sessionToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Session shutting down.
            }
            catch (Exception ex)
            {
                await TryWriteErrorAsync(clientStream, 502, "Bad Gateway", ex.Message, "upstream_error", sessionToken).ConfigureAwait(false);
            }
        }

        private async Task HandleDirectAsync(
            ActiveConnection connection,
            NetworkStream clientStream,
            ParsedHttpProxyRequest request,
            byte[] clientLeftover,
            CancellationToken handshakeToken,
            CancellationToken sessionToken)
        {
            var upstream = await OpenTcpAsync(request.TargetHost, request.TargetPort, handshakeToken).ConfigureAwait(false);
            connection.AttachUpstream(upstream, upstream.GetStream());
            var upstreamStream = connection.UpstreamStream!;

            await CompleteNonHttpProxyTunnelAsync(clientStream, upstreamStream, request, clientLeftover, handshakeToken, sessionToken)
                .ConfigureAwait(false);
        }

        private async Task HandleSocks5UpstreamAsync(
            ActiveConnection connection,
            NetworkStream clientStream,
            ParsedHttpProxyRequest request,
            byte[] clientLeftover,
            CancellationToken handshakeToken,
            CancellationToken sessionToken)
        {
            var upstream = await OpenTcpAsync(UpstreamProxy.Host, UpstreamProxy.Port, handshakeToken).ConfigureAwait(false);
            var upstreamStream = upstream.GetStream();
            connection.AttachUpstream(upstream, upstreamStream);

            await Socks5HandshakeHelper
                .PerformHandshakeAndConnectAsync(
                    upstreamStream,
                    request.TargetHost,
                    request.TargetPort,
                    UpstreamProxy.Username,
                    UpstreamProxy.Password,
                    handshakeToken)
                .ConfigureAwait(false);

            await CompleteNonHttpProxyTunnelAsync(clientStream, upstreamStream, request, clientLeftover, handshakeToken, sessionToken)
                .ConfigureAwait(false);
        }

        private async Task CompleteNonHttpProxyTunnelAsync(
            NetworkStream clientStream,
            Stream upstreamStream,
            ParsedHttpProxyRequest request,
            byte[] clientLeftover,
            CancellationToken handshakeToken,
            CancellationToken sessionToken)
        {
            if (request.IsConnect)
            {
                await clientStream.WriteAsync(ConnectEstablishedBytes, handshakeToken).ConfigureAwait(false);
                await clientStream.FlushAsync(handshakeToken).ConfigureAwait(false);

                if (clientLeftover.Length > 0)
                {
                    await upstreamStream.WriteAsync(clientLeftover, handshakeToken).ConfigureAwait(false);
                    await upstreamStream.FlushAsync(handshakeToken).ConfigureAwait(false);
                }
            }
            else
            {
                var rewritten = HttpProxyProtocolHelper.RewritePlainHttpRequest(request, useOriginForm: true, null, null);
                await upstreamStream.WriteAsync(rewritten, handshakeToken).ConfigureAwait(false);
                if (clientLeftover.Length > 0)
                {
                    await upstreamStream.WriteAsync(clientLeftover, handshakeToken).ConfigureAwait(false);
                }

                await upstreamStream.FlushAsync(handshakeToken).ConfigureAwait(false);
            }

            await RelayBidirectionalAsync(clientStream, upstreamStream, sessionToken).ConfigureAwait(false);
        }

        private async Task HandleHttpOrHttpsUpstreamAsync(
            ActiveConnection connection,
            NetworkStream clientStream,
            ParsedHttpProxyRequest request,
            byte[] clientLeftover,
            CancellationToken handshakeToken,
            CancellationToken sessionToken)
        {
            var upstream = await OpenTcpAsync(UpstreamProxy.Host, UpstreamProxy.Port, handshakeToken).ConfigureAwait(false);
            Stream upstreamStream = upstream.GetStream();

            if (UpstreamProxy.ProxyType == ProxyType.Https)
            {
                var sslStream = new SslStream(
                    upstreamStream,
                    leaveInnerStreamOpen: false,
                    _options.UpstreamCertificateValidationCallback);
                connection.AttachUpstream(upstream, sslStream);

                await sslStream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = UpstreamProxy.Host,
                }, handshakeToken).ConfigureAwait(false);

                upstreamStream = sslStream;
            }
            else
            {
                connection.AttachUpstream(upstream, upstreamStream);
            }

            if (request.IsConnect)
            {
                var connectBytes = HttpProxyProtocolHelper.BuildConnectRequest(
                    request.TargetHost,
                    request.TargetPort,
                    UpstreamProxy.Username,
                    UpstreamProxy.Password);
                await upstreamStream.WriteAsync(connectBytes, handshakeToken).ConfigureAwait(false);
                await upstreamStream.FlushAsync(handshakeToken).ConfigureAwait(false);

                var proxyResponse = await HttpProxyProtocolHelper
                    .ReadHttpHeadAsync(upstreamStream, _options.MaxHeaderBytes, handshakeToken)
                    .ConfigureAwait(false);

                if (proxyResponse is null)
                {
                    throw new EndOfStreamException("Upstream HTTP proxy closed the connection during CONNECT.");
                }

                var statusCode = HttpProxyProtocolHelper.ParseResponseStatusCode(proxyResponse.HeaderText);
                if (statusCode == 407)
                {
                    throw new UnauthorizedAccessException("Upstream HTTP proxy rejected proxy credentials.");
                }

                if (statusCode is < 200 or >= 300)
                {
                    throw new IOException($"Upstream HTTP proxy CONNECT failed with HTTP {statusCode}.");
                }

                await clientStream.WriteAsync(ConnectEstablishedBytes, handshakeToken).ConfigureAwait(false);
                if (proxyResponse.LeftoverBytes.Length > 0)
                {
                    await clientStream.WriteAsync(proxyResponse.LeftoverBytes, handshakeToken).ConfigureAwait(false);
                }

                await clientStream.FlushAsync(handshakeToken).ConfigureAwait(false);

                if (clientLeftover.Length > 0)
                {
                    await upstreamStream.WriteAsync(clientLeftover, handshakeToken).ConfigureAwait(false);
                    await upstreamStream.FlushAsync(handshakeToken).ConfigureAwait(false);
                }

                await RelayBidirectionalAsync(clientStream, upstreamStream, sessionToken).ConfigureAwait(false);
            }
            else
            {
                var forwarded = HttpProxyProtocolHelper.RewritePlainHttpRequest(
                    request,
                    useOriginForm: false,
                    UpstreamProxy.Username,
                    UpstreamProxy.Password);
                await upstreamStream.WriteAsync(forwarded, handshakeToken).ConfigureAwait(false);
                if (clientLeftover.Length > 0)
                {
                    await upstreamStream.WriteAsync(clientLeftover, handshakeToken).ConfigureAwait(false);
                }

                await upstreamStream.FlushAsync(handshakeToken).ConfigureAwait(false);

                var proxyResponse = await HttpProxyProtocolHelper
                    .ReadHttpHeadAsync(upstreamStream, _options.MaxHeaderBytes, handshakeToken)
                    .ConfigureAwait(false);

                if (proxyResponse is null)
                {
                    throw new EndOfStreamException("Upstream HTTP proxy closed the connection without responding.");
                }

                var statusCode = HttpProxyProtocolHelper.ParseResponseStatusCode(proxyResponse.HeaderText);
                if (statusCode == 407)
                {
                    throw new UnauthorizedAccessException("Upstream HTTP proxy rejected proxy credentials.");
                }

                await clientStream.WriteAsync(proxyResponse.HeaderBytes, handshakeToken).ConfigureAwait(false);
                if (proxyResponse.LeftoverBytes.Length > 0)
                {
                    await clientStream.WriteAsync(proxyResponse.LeftoverBytes, handshakeToken).ConfigureAwait(false);
                }

                await clientStream.FlushAsync(handshakeToken).ConfigureAwait(false);

                await RelayBidirectionalAsync(clientStream, upstreamStream, sessionToken).ConfigureAwait(false);
            }
        }

        private async Task<TcpClient> OpenTcpAsync(string host, int port, CancellationToken handshakeToken)
        {
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(handshakeToken);
            connectCts.CancelAfter(_options.ConnectTimeout);

            var tcp = new TcpClient { NoDelay = true };
            try
            {
                await tcp.ConnectAsync(host, port, connectCts.Token).ConfigureAwait(false);
                return tcp;
            }
            catch
            {
                tcp.Dispose();
                throw;
            }
        }

        private async Task RelayBidirectionalAsync(Stream clientStream, Stream upstreamStream, CancellationToken sessionToken)
        {
            using var relayCts = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
            var c2u = CopyOneWayAsync(clientStream, upstreamStream, relayCts.Token);
            var u2c = CopyOneWayAsync(upstreamStream, clientStream, relayCts.Token);

            var finished = await Task.WhenAny(c2u, u2c).ConfigureAwait(false);
            try
            {
                await finished.ConfigureAwait(false);
                // Allow the opposite direction to finish transmitting cleanly after half-close EOF.
                var remaining = ReferenceEquals(finished, c2u) ? u2c : c2u;
                await remaining.ConfigureAwait(false);
            }
            catch
            {
                relayCts.Cancel();
                try
                {
                    await Task.WhenAll(c2u, u2c).ConfigureAwait(false);
                }
                catch
                {
                }
            }
        }

        private async Task CopyOneWayAsync(Stream source, Stream destination, CancellationToken cancellationToken)
        {
            var buffer = ArrayPool<byte>.Shared.Rent(_options.RelayBufferSize);
            try
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    var read = await source.ReadAsync(buffer.AsMemory(0, _options.RelayBufferSize), cancellationToken).ConfigureAwait(false);
                    if (read == 0)
                    {
                        TryShutdownSend(destination);
                        break;
                    }

                    await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (IOException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        private static void TryShutdownSend(Stream stream)
        {
            try
            {
                if (stream is NetworkStream ns)
                {
                    ns.Socket.Shutdown(SocketShutdown.Send);
                }
            }
            catch
            {
            }
        }

        private static async Task TryWriteErrorAsync(
            Stream clientStream,
            int statusCode,
            string reasonPhrase,
            string message,
            string errorCode,
            CancellationToken cancellationToken)
        {
            try
            {
                var bytes = HttpProxyProtocolHelper.BuildHttpErrorResponse(statusCode, reasonPhrase, message, errorCode);
                await clientStream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                await clientStream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            catch
            {
            }
        }
    }

    private sealed class ActiveConnection(TcpClient client)
    {
        private readonly object _lock = new();
        private TcpClient? _upstreamClient;
        private Stream? _upstreamStream;
        private bool _aborted;

        public TcpClient Client { get; } = client;
        public Stream? UpstreamStream => Volatile.Read(ref _upstreamStream);
        public Task Completion { get; set; } = Task.CompletedTask;

        public void AttachUpstream(TcpClient upstreamClient, Stream upstreamStream)
        {
            lock (_lock)
            {
                if (_aborted)
                {
                    upstreamStream.Dispose();
                    upstreamClient.Dispose();
                    throw new ObjectDisposedException(nameof(ActiveConnection));
                }

                _upstreamClient = upstreamClient;
                _upstreamStream = upstreamStream;
            }
        }

        public void Abort()
        {
            TcpClient? upstreamClient;
            Stream? upstreamStream;

            lock (_lock)
            {
                if (_aborted)
                {
                    return;
                }

                _aborted = true;
                upstreamClient = _upstreamClient;
                upstreamStream = _upstreamStream;
                _upstreamClient = null;
                _upstreamStream = null;
            }

            try { Client.Close(); } catch { }
            try { Client.Dispose(); } catch { }
            try { upstreamStream?.Dispose(); } catch { }
            try { upstreamClient?.Close(); } catch { }
            try { upstreamClient?.Dispose(); } catch { }
        }
    }
}
