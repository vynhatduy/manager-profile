using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Models;
using ManagerProfile.Infrastructure.Proxies;

namespace ManagerProfile.Infra.Tests;

public sealed class LocalProxyBridgeTests : IAsyncLifetime
{
    private readonly SqliteTestDatabase _db = new();

    public Task InitializeAsync() => _db.InitializeAsync();
    public Task DisposeAsync() => _db.DisposeAsync();

    [Fact]
    public async Task HttpUpstream_BasicAuth_PlainHttpGetAndPost_InjectsAuthAndRelaysBody()
    {
        await using var targetServer = await MockHttpTargetServer.StartAsync((method, path, body) =>
            $"OK|{method}|{path}|{body}");
        await using var upstreamProxy = await MockHttpUpstreamProxy.StartAsync(
            expectedUser: "alice",
            expectedPass: "s3cr3t",
            useTls: false);

        await using var bridge = new LocalProxyBridge();
        await using var session = await bridge.StartAsync(new ProxyServer
        {
            ProxyType = ProxyType.Http,
            Host = "127.0.0.1",
            Port = upstreamProxy.Port,
            Username = "alice",
            Password = "s3cr3t",
        });

        using var handler = new SocketsHttpHandler { Proxy = new WebProxy(session.LocalProxyUrl), UseProxy = true };
        using var client = new HttpClient(handler);

        var getResponse = await client.GetStringAsync($"http://127.0.0.1:{targetServer.Port}/items?a=1");
        Assert.Equal("OK|GET|/items?a=1|", getResponse);

        using var postContent = new StringContent("payload-123", Encoding.UTF8, "text/plain");
        var postResponse = await client.PostAsync($"http://127.0.0.1:{targetServer.Port}/submit", postContent);
        Assert.Equal("OK|POST|/submit|payload-123", await postResponse.Content.ReadAsStringAsync());
        Assert.True(upstreamProxy.SawValidAuth);
    }

    [Fact]
    public async Task HttpUpstream_ConnectTunnel_RelaysBidirectionalData()
    {
        await using var echoServer = await MockEchoServer.StartAsync();
        await using var upstreamProxy = await MockHttpUpstreamProxy.StartAsync("bob", "pw42", useTls: false);

        await using var bridge = new LocalProxyBridge();
        await using var session = await bridge.StartAsync(new ProxyServer
        {
            ProxyType = ProxyType.Http,
            Host = "127.0.0.1",
            Port = upstreamProxy.Port,
            Username = "bob",
            Password = "pw42",
        });

        var reply = await SendConnectAndEchoAsync(session.LocalPort, $"127.0.0.1:{echoServer.Port}", "hello-connect");
        Assert.Equal("ECHO:hello-connect", reply);
        Assert.True(upstreamProxy.SawValidAuth);
    }

    [Fact]
    public async Task HttpUpstream_WrongPassword_Returns502WithoutProxyAuthenticateHeader()
    {
        await using var targetServer = await MockHttpTargetServer.StartAsync((_, _, _) => "should-not-reach");
        await using var upstreamProxy = await MockHttpUpstreamProxy.StartAsync("alice", "correct", useTls: false);

        await using var bridge = new LocalProxyBridge();
        await using var session = await bridge.StartAsync(new ProxyServer
        {
            ProxyType = ProxyType.Http,
            Host = "127.0.0.1",
            Port = upstreamProxy.Port,
            Username = "alice",
            Password = "wrong",
        });

        // Plain HTTP failure.
        var plainRaw = await SendRawRequestAsync(
            session.LocalPort,
            $"GET http://127.0.0.1:{targetServer.Port}/secret HTTP/1.1\r\nHost: 127.0.0.1:{targetServer.Port}\r\n\r\n");
        Assert.StartsWith("HTTP/1.1 502 Bad Gateway", plainRaw);
        Assert.Contains("X-ManagerProfile-Proxy-Error: upstream_auth_failed", plainRaw);
        Assert.DoesNotContain("Proxy-Authenticate", plainRaw, StringComparison.OrdinalIgnoreCase);

        // CONNECT tunnel failure.
        var connectRaw = await SendRawRequestAsync(
            session.LocalPort,
            $"CONNECT 127.0.0.1:{targetServer.Port} HTTP/1.1\r\nHost: 127.0.0.1:{targetServer.Port}\r\n\r\n");
        Assert.StartsWith("HTTP/1.1 502 Bad Gateway", connectRaw);
        Assert.Contains("X-ManagerProfile-Proxy-Error: upstream_auth_failed", connectRaw);
        Assert.DoesNotContain("Proxy-Authenticate", connectRaw, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task HttpsUpstream_WithTlsAndBasicAuth_ConnectTunnelWorks()
    {
        using var cert = CreateSelfSignedLoopbackCert();
        await using var echoServer = await MockEchoServer.StartAsync();
        await using var upstreamProxy = await MockHttpUpstreamProxy.StartAsync("tlsuser", "tlspass", useTls: true, cert);

        await using var bridge = new LocalProxyBridge(new LocalProxyBridgeOptions
        {
            UpstreamCertificateValidationCallback = (_, presented, _, _) =>
                presented is not null && presented.GetCertHashString() == cert.GetCertHashString(),
        });

        await using var session = await bridge.StartAsync(new ProxyServer
        {
            ProxyType = ProxyType.Https,
            Host = "127.0.0.1",
            Port = upstreamProxy.Port,
            Username = "tlsuser",
            Password = "tlspass",
        });

        var reply = await SendConnectAndEchoAsync(session.LocalPort, $"127.0.0.1:{echoServer.Port}", "tls-tunnel");
        Assert.Equal("ECHO:tls-tunnel", reply);
        Assert.True(upstreamProxy.SawValidAuth);
    }

    [Fact]
    public async Task Socks5Upstream_DomainHostname_UsesAtyp0x03_PreventsDnsLeak_AndSupportsRfc1929Auth()
    {
        await using var targetServer = await MockHttpTargetServer.StartAsync((method, path, _) =>
            $"SOCKS5_OK|{method}|{path}");
        await using var socksProxy = await MockSocks5Proxy.StartAsync(
            expectedUser: "socksuser",
            expectedPass: "sockspass",
            redirectHost: "127.0.0.1",
            redirectPort: targetServer.Port);

        await using var bridge = new LocalProxyBridge();
        await using var session = await bridge.StartAsync(new ProxyServer
        {
            ProxyType = ProxyType.Socks5,
            Host = "127.0.0.1",
            Port = socksProxy.Port,
            Username = "socksuser",
            Password = "sockspass",
        });

        using var handler = new SocketsHttpHandler { Proxy = new WebProxy(session.LocalProxyUrl), UseProxy = true };
        using var client = new HttpClient(handler);

        // Non-existent domain proves bridge never resolves locally; mock SOCKS5 receives ATYP=0x03.
        var body = await client.GetStringAsync("http://no-local-dns.invalid:44321/check");
        Assert.Equal("SOCKS5_OK|GET|/check", body);
        Assert.Equal(0x03, socksProxy.LastAddressType);
        Assert.Equal("no-local-dns.invalid", socksProxy.LastTargetHost);
        Assert.Equal(44321, socksProxy.LastTargetPort);
        Assert.True(socksProxy.SawValidAuth);
    }

    [Fact]
    public async Task Socks5Upstream_ConnectTunnel_AndNoAuth_WorkCleanly()
    {
        await using var echoServer = await MockEchoServer.StartAsync();
        await using var socksProxy = await MockSocks5Proxy.StartAsync(
            expectedUser: null,
            expectedPass: null,
            redirectHost: "127.0.0.1",
            redirectPort: echoServer.Port);

        await using var bridge = new LocalProxyBridge();
        await using var session = await bridge.StartAsync(new ProxyServer
        {
            ProxyType = ProxyType.Socks5,
            Host = "127.0.0.1",
            Port = socksProxy.Port,
        });

        var reply = await SendConnectAndEchoAsync(session.LocalPort, "echo-target.invalid:9999", "socks-echo");
        Assert.Equal("ECHO:socks-echo", reply);
        Assert.Equal(0x03, socksProxy.LastAddressType);
        Assert.Equal("echo-target.invalid", socksProxy.LastTargetHost);
        Assert.Equal(9999, socksProxy.LastTargetPort);
    }

    [Fact]
    public async Task Socks5Upstream_WrongPassword_Returns502WithoutProxyAuthenticate()
    {
        await using var echoServer = await MockEchoServer.StartAsync();
        await using var socksProxy = await MockSocks5Proxy.StartAsync("good", "secret", "127.0.0.1", echoServer.Port);

        await using var bridge = new LocalProxyBridge();
        await using var session = await bridge.StartAsync(new ProxyServer
        {
            ProxyType = ProxyType.Socks5,
            Host = "127.0.0.1",
            Port = socksProxy.Port,
            Username = "good",
            Password = "bad",
        });

        var response = await SendRawRequestAsync(
            session.LocalPort,
            "CONNECT echo-target.invalid:443 HTTP/1.1\r\nHost: echo-target.invalid:443\r\n\r\n");
        Assert.StartsWith("HTTP/1.1 502 Bad Gateway", response);
        Assert.Contains("X-ManagerProfile-Proxy-Error: upstream_auth_failed", response);
        Assert.DoesNotContain("Proxy-Authenticate", response, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task StopAsync_CancelsActiveTunnelAndReleasesPortImmediately()
    {
        await using var echoServer = await MockEchoServer.StartAsync();
        await using var upstreamProxy = await MockHttpUpstreamProxy.StartAsync(null, null, useTls: false);

        await using var bridge = new LocalProxyBridge();
        var session = await bridge.StartAsync(new ProxyServer
        {
            ProxyType = ProxyType.Http,
            Host = "127.0.0.1",
            Port = upstreamProxy.Port,
        });

        var localPort = session.LocalPort;
        using var heldClient = new TcpClient();
        await heldClient.ConnectAsync(IPAddress.Loopback, localPort);
        var stream = heldClient.GetStream();
        var connectReq = Encoding.ASCII.GetBytes($"CONNECT 127.0.0.1:{echoServer.Port} HTTP/1.1\r\nHost: 127.0.0.1:{echoServer.Port}\r\n\r\n");
        await stream.WriteAsync(connectReq);
        var respBuf = new byte[128];
        var read = await stream.ReadAsync(respBuf);
        Assert.Contains("200 Connection Established", Encoding.ASCII.GetString(respBuf, 0, read));
        Assert.Equal(1, bridge.ActiveSessionCount);

        await session.StopAsync().WaitAsync(TimeSpan.FromSeconds(2));

        Assert.False(session.IsRunning);
        Assert.Equal(0, bridge.ActiveSessionCount);
        Assert.Equal(0, session.ActiveConnectionCount);

        // Subsequent connections to the released port must fail.
        using var probe = new TcpClient();
        await Assert.ThrowsAsync<SocketException>(() => probe.ConnectAsync(IPAddress.Loopback, localPort));
    }

    [Fact]
    public async Task ProxyCheckerService_EndToEndOffline_UpdatesSqliteOnSuccessAndFailure()
    {
        await using var geoTarget = await MockHttpTargetServer.StartAsync((_, _, _) =>
            """{"success":true,"ip":"203.0.113.42","country_code":"VN","timezone":{"id":"Asia/Ho_Chi_Minh"}}""",
            contentType: "application/json");
        await using var upstreamProxy = await MockHttpUpstreamProxy.StartAsync("chk", "pass", useTls: false);

        await using var bridge = new LocalProxyBridge();
        var checker = new ProxyCheckerService(
            bridge,
            _db.Proxies,
            new IpWhoIsGeoIpProvider($"http://127.0.0.1:{geoTarget.Port}/json"),
            new ProxyCheckerOptions { Timeout = TimeSpan.FromSeconds(5) });

        var goodProxy = await _db.Proxies.CreateAsync(new ProxyServer
        {
            Name = "VN Proxy",
            ProxyType = ProxyType.Http,
            Host = "127.0.0.1",
            Port = upstreamProxy.Port,
            Username = "chk",
            Password = "pass",
        });

        var okResult = await checker.CheckAndUpdateAsync(goodProxy);
        Assert.True(okResult.IsOnline);
        Assert.NotNull(okResult.LatencyMs);
        Assert.Equal("203.0.113.42", okResult.ExitIp);
        Assert.Equal("VN", okResult.CountryCode);
        Assert.Equal("Asia/Ho_Chi_Minh", okResult.Timezone);
        Assert.Equal("vi-VN", okResult.Locale);
        Assert.Equal(0, bridge.ActiveSessionCount);

        var reloadedGood = (await _db.Proxies.GetByIdAsync(goodProxy.Id))!;
        Assert.Equal(ProxyStatus.Online, reloadedGood.Status);
        Assert.Equal("203.0.113.42", reloadedGood.LastIp);
        Assert.Equal("vi-VN", reloadedGood.Locale);

        // Wrong password marks proxy Offline without throwing.
        var badProxy = await _db.Proxies.CreateAsync(new ProxyServer
        {
            Name = "Bad Auth Proxy",
            ProxyType = ProxyType.Http,
            Host = "127.0.0.1",
            Port = upstreamProxy.Port,
            Username = "chk",
            Password = "wrong",
        });

        var failResult = await checker.CheckAndUpdateAsync(badProxy);
        Assert.False(failResult.IsOnline);
        Assert.NotNull(failResult.ErrorMessage);
        Assert.Equal(ProxyStatus.Offline, (await _db.Proxies.GetByIdAsync(badProxy.Id))!.Status);
        Assert.Equal(0, bridge.ActiveSessionCount);
    }

    [Fact]
    public void IpWhoIsGeoIpProvider_ParseResponse_SupportsAlternateSchemaAndFailurePayload()
    {
        var alt = IpWhoIsGeoIpProvider.ParseResponse("""{"query":"198.51.100.7","countryCode":"JP","timezone":"Asia/Tokyo"}""");
        Assert.Equal("198.51.100.7", alt.Ip);
        Assert.Equal("JP", alt.CountryCode);
        Assert.Equal("Asia/Tokyo", alt.Timezone);
        Assert.Equal("ja-JP", alt.Locale);

        Assert.Throws<InvalidOperationException>(() =>
            IpWhoIsGeoIpProvider.ParseResponse("""{"success":false,"message":"reserved range"}"""));
    }

    [Fact]
    public async Task ReadHttpHeadAsync_DetectsTerminatorInSingleReadAndAcrossSplitChunks()
    {
        // Regression test: search start must be anchored to previous buffer length, not new buffer length.
        var singlePayload = Encoding.ASCII.GetBytes("GET /ok HTTP/1.1\r\nHost: example.com\r\n\r\nBODY");
        using (var singleStream = new MemoryStream(singlePayload))
        {
            var parsed = await HttpProxyProtocolHelper.ReadHttpHeadAsync(singleStream, 4096, CancellationToken.None);
            Assert.NotNull(parsed);
            Assert.Equal("GET /ok HTTP/1.1\r\nHost: example.com", parsed.HeaderText);
            Assert.Equal("BODY", Encoding.ASCII.GetString(parsed.LeftoverBytes));
        }

        // Terminator split across 1-byte reads stops exactly at "\r\n\r\n"; remaining body stays unread in the stream.
        using (var trickleStream = new SingleByteReadStream(singlePayload))
        {
            var parsed = await HttpProxyProtocolHelper.ReadHttpHeadAsync(trickleStream, 4096, CancellationToken.None);
            Assert.NotNull(parsed);
            Assert.Equal("GET /ok HTTP/1.1\r\nHost: example.com", parsed.HeaderText);
            Assert.Empty(parsed.LeftoverBytes);

            using var remaining = new MemoryStream();
            await trickleStream.CopyToAsync(remaining);
            Assert.Equal("BODY", Encoding.ASCII.GetString(remaining.ToArray()));
        }
    }

    private sealed class SingleByteReadStream(byte[] data) : Stream
    {
        private int _pos;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => data.Length;
        public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_pos >= data.Length || buffer.Length == 0)
            {
                return ValueTask.FromResult(0);
            }

            buffer.Span[0] = data[_pos++];
            return ValueTask.FromResult(1);
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static async Task<string> SendConnectAndEchoAsync(int bridgePort, string targetAuthority, string message)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, bridgePort);
        var stream = client.GetStream();

        var connectBytes = Encoding.ASCII.GetBytes($"CONNECT {targetAuthority} HTTP/1.1\r\nHost: {targetAuthority}\r\n\r\n");
        await stream.WriteAsync(connectBytes);

        var head = await HttpProxyProtocolHelper.ReadHttpHeadAsync(stream, 8192, CancellationToken.None);
        Assert.NotNull(head);
        Assert.StartsWith("HTTP/1.1 200", head.HeaderText);

        var msgBytes = Encoding.UTF8.GetBytes(message);
        await stream.WriteAsync(msgBytes);
        await stream.FlushAsync();
        client.Client.Shutdown(SocketShutdown.Send);

        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static async Task<string> SendRawRequestAsync(int bridgePort, string rawRequest)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, bridgePort);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(rawRequest));
        await stream.FlushAsync();

        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static X509Certificate2 CreateSelfSignedLoopbackCert()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=127.0.0.1", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(san.Build());
        using var ephemeral = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return new X509Certificate2(ephemeral.Export(X509ContentType.Pfx));
    }

    private sealed class MockEchoServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loop;

        public int Port { get; }

        private MockEchoServer()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _loop = Task.Run(AcceptLoopAsync);
        }

        public static Task<MockEchoServer> StartAsync() => Task.FromResult(new MockEchoServer());

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    var client = await _listener.AcceptTcpClientAsync(_cts.Token);
                    _ = Task.Run(async () =>
                    {
                        using (client)
                        {
                            var stream = client.GetStream();
                            var buf = new byte[4096];
                            var read = await stream.ReadAsync(buf);
                            if (read > 0)
                            {
                                var reply = Encoding.UTF8.GetBytes("ECHO:" + Encoding.UTF8.GetString(buf, 0, read));
                                await stream.WriteAsync(reply);
                                await stream.FlushAsync();
                            }
                        }
                    });
                }
                catch
                {
                    break;
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            _listener.Stop();
            try { await _loop; } catch { }
            _cts.Dispose();
        }
    }

    private sealed class MockHttpTargetServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly Func<string, string, string, string> _handler;
        private readonly string _contentType;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loop;

        public int Port { get; }

        private MockHttpTargetServer(Func<string, string, string, string> handler, string contentType)
        {
            _handler = handler;
            _contentType = contentType;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _loop = Task.Run(AcceptLoopAsync);
        }

        public static Task<MockHttpTargetServer> StartAsync(
            Func<string, string, string, string> handler,
            string contentType = "text/plain")
            => Task.FromResult(new MockHttpTargetServer(handler, contentType));

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    var client = await _listener.AcceptTcpClientAsync(_cts.Token);
                    _ = Task.Run(async () =>
                    {
                        using (client)
                        {
                            var stream = client.GetStream();
                            var head = await HttpProxyProtocolHelper.ReadHttpHeadAsync(stream, 16384, CancellationToken.None);
                            if (head is null) return;

                            var parsed = HttpProxyProtocolHelper.ParseRequest(head.HeaderText);
                            var contentLength = parsed.Headers
                                .Where(h => string.Equals(h.Key, "Content-Length", StringComparison.OrdinalIgnoreCase))
                                .Select(h => int.TryParse(h.Value, out var len) ? len : 0)
                                .FirstOrDefault();

                            var bodyBytes = new List<byte>(head.LeftoverBytes);
                            while (bodyBytes.Count < contentLength)
                            {
                                var chunk = new byte[contentLength - bodyBytes.Count];
                                var read = await stream.ReadAsync(chunk);
                                if (read == 0) break;
                                bodyBytes.AddRange(chunk.AsSpan(0, read).ToArray());
                            }

                            var bodyText = Encoding.UTF8.GetString(bodyBytes.ToArray());
                            var responseBody = Encoding.UTF8.GetBytes(_handler(parsed.Method, parsed.OriginFormTarget, bodyText));
                            var header = Encoding.ASCII.GetBytes(
                                $"HTTP/1.1 200 OK\r\nContent-Type: {_contentType}\r\nContent-Length: {responseBody.Length}\r\nConnection: close\r\n\r\n");
                            await stream.WriteAsync(header);
                            await stream.WriteAsync(responseBody);
                            await stream.FlushAsync();
                        }
                    });
                }
                catch
                {
                    break;
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            _listener.Stop();
            try { await _loop; } catch { }
            _cts.Dispose();
        }
    }

    private sealed class MockHttpUpstreamProxy : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly string? _expectedAuthHeader;
        private readonly bool _useTls;
        private readonly X509Certificate2? _cert;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loop;

        public int Port { get; }
        public bool SawValidAuth { get; private set; }

        private MockHttpUpstreamProxy(string? expectedUser, string? expectedPass, bool useTls, X509Certificate2? cert)
        {
            _useTls = useTls;
            _cert = cert;
            _expectedAuthHeader = expectedUser is not null
                ? "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{expectedUser}:{expectedPass ?? string.Empty}"))
                : null;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _loop = Task.Run(AcceptLoopAsync);
        }

        public static Task<MockHttpUpstreamProxy> StartAsync(
            string? expectedUser,
            string? expectedPass,
            bool useTls,
            X509Certificate2? cert = null)
            => Task.FromResult(new MockHttpUpstreamProxy(expectedUser, expectedPass, useTls, cert));

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    var client = await _listener.AcceptTcpClientAsync(_cts.Token);
                    _ = Task.Run(() => HandleAsync(client));
                }
                catch
                {
                    break;
                }
            }
        }

        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                Stream stream = client.GetStream();
                SslStream? ssl = null;
                try
                {
                    if (_useTls && _cert is not null)
                    {
                        ssl = new SslStream(stream, leaveInnerStreamOpen: false);
                        await ssl.AuthenticateAsServerAsync(_cert);
                        stream = ssl;
                    }

                    var head = await HttpProxyProtocolHelper.ReadHttpHeadAsync(stream, 16384, CancellationToken.None);
                    if (head is null) return;

                    var req = HttpProxyProtocolHelper.ParseRequest(head.HeaderText);
                    if (_expectedAuthHeader is not null)
                    {
                        var auth = req.Headers
                            .FirstOrDefault(h => string.Equals(h.Key, "Proxy-Authorization", StringComparison.OrdinalIgnoreCase)).Value;
                        if (!string.Equals(auth, _expectedAuthHeader, StringComparison.Ordinal))
                        {
                            var deny = Encoding.ASCII.GetBytes(
                                "HTTP/1.1 407 Proxy Authentication Required\r\nProxy-Authenticate: Basic realm=\"test\"\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                            await stream.WriteAsync(deny);
                            await stream.FlushAsync();
                            return;
                        }

                        SawValidAuth = true;
                    }

                    using var target = new TcpClient();
                    await target.ConnectAsync(req.TargetHost, req.TargetPort);
                    var targetStream = target.GetStream();

                    if (req.IsConnect)
                    {
                        await stream.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray());
                        await stream.FlushAsync();
                        if (head.LeftoverBytes.Length > 0)
                        {
                            await targetStream.WriteAsync(head.LeftoverBytes);
                        }
                    }
                    else
                    {
                        var rewritten = HttpProxyProtocolHelper.RewritePlainHttpRequest(req, useOriginForm: true, null, null);
                        await targetStream.WriteAsync(rewritten);
                        if (head.LeftoverBytes.Length > 0)
                        {
                            await targetStream.WriteAsync(head.LeftoverBytes);
                        }

                        await targetStream.FlushAsync();
                    }

                    var t1 = RelayAsync(stream, targetStream, target.Client);
                    var t2 = RelayAsync(targetStream, stream, client.Client);
                    await Task.WhenAll(t1, t2);
                }
                catch
                {
                }
                finally
                {
                    ssl?.Dispose();
                }
            }
        }

        private static async Task RelayAsync(Stream src, Stream dst, Socket dstSocket)
        {
            try
            {
                await src.CopyToAsync(dst);
                try { dstSocket.Shutdown(SocketShutdown.Send); } catch { }
            }
            catch
            {
            }
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            _listener.Stop();
            try { await _loop; } catch { }
            _cts.Dispose();
        }
    }

    private sealed class MockSocks5Proxy : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly string? _expectedUser;
        private readonly string? _expectedPass;
        private readonly string _redirectHost;
        private readonly int _redirectPort;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loop;

        public int Port { get; }
        public byte LastAddressType { get; private set; }
        public string? LastTargetHost { get; private set; }
        public int LastTargetPort { get; private set; }
        public bool SawValidAuth { get; private set; }

        private MockSocks5Proxy(string? expectedUser, string? expectedPass, string redirectHost, int redirectPort)
        {
            _expectedUser = expectedUser;
            _expectedPass = expectedPass;
            _redirectHost = redirectHost;
            _redirectPort = redirectPort;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _loop = Task.Run(AcceptLoopAsync);
        }

        public static Task<MockSocks5Proxy> StartAsync(string? expectedUser, string? expectedPass, string redirectHost, int redirectPort)
            => Task.FromResult(new MockSocks5Proxy(expectedUser, expectedPass, redirectHost, redirectPort));

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    var client = await _listener.AcceptTcpClientAsync(_cts.Token);
                    _ = Task.Run(() => HandleAsync(client));
                }
                catch
                {
                    break;
                }
            }
        }

        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                var stream = client.GetStream();
                try
                {
                    var greetingHeader = new byte[2];
                    await ReadExactlyAsync(stream, greetingHeader);
                    var methods = new byte[greetingHeader[1]];
                    await ReadExactlyAsync(stream, methods);

                    if (_expectedUser is not null)
                    {
                        if (!methods.Contains((byte)0x02))
                        {
                            await stream.WriteAsync(new byte[] { 0x05, 0xFF });
                            return;
                        }

                        await stream.WriteAsync(new byte[] { 0x05, 0x02 });
                        var authVer = new byte[2];
                        await ReadExactlyAsync(stream, authVer);
                        var userBytes = new byte[authVer[1]];
                        await ReadExactlyAsync(stream, userBytes);
                        var passLenBuf = new byte[1];
                        await ReadExactlyAsync(stream, passLenBuf);
                        var passBytes = new byte[passLenBuf[0]];
                        await ReadExactlyAsync(stream, passBytes);

                        var user = Encoding.UTF8.GetString(userBytes);
                        var pass = Encoding.UTF8.GetString(passBytes);
                        if (user != _expectedUser || pass != (_expectedPass ?? string.Empty))
                        {
                            await stream.WriteAsync(new byte[] { 0x01, 0x01 });
                            return;
                        }

                        SawValidAuth = true;
                        await stream.WriteAsync(new byte[] { 0x01, 0x00 });
                    }
                    else
                    {
                        await stream.WriteAsync(new byte[] { 0x05, 0x00 });
                    }

                    var reqHead = new byte[4];
                    await ReadExactlyAsync(stream, reqHead);
                    LastAddressType = reqHead[3];

                    if (LastAddressType == 0x03)
                    {
                        var lenBuf = new byte[1];
                        await ReadExactlyAsync(stream, lenBuf);
                        var domainBuf = new byte[lenBuf[0]];
                        await ReadExactlyAsync(stream, domainBuf);
                        LastTargetHost = Encoding.ASCII.GetString(domainBuf);
                    }
                    else if (LastAddressType == 0x01)
                    {
                        var ipBuf = new byte[4];
                        await ReadExactlyAsync(stream, ipBuf);
                        LastTargetHost = new IPAddress(ipBuf).ToString();
                    }

                    var portBuf = new byte[2];
                    await ReadExactlyAsync(stream, portBuf);
                    LastTargetPort = BinaryPrimitives.ReadUInt16BigEndian(portBuf);

                    using var target = new TcpClient();
                    await target.ConnectAsync(_redirectHost, _redirectPort);
                    var targetStream = target.GetStream();

                    await stream.WriteAsync(new byte[] { 0x05, 0x00, 0x00, 0x01, 127, 0, 0, 1, 0, 0 });
                    await stream.FlushAsync();

                    var t1 = RelayAsync(stream, targetStream, target.Client);
                    var t2 = RelayAsync(targetStream, stream, client.Client);
                    await Task.WhenAll(t1, t2);
                }
                catch
                {
                }
            }
        }

        private static async Task ReadExactlyAsync(Stream stream, byte[] buffer)
        {
            var offset = 0;
            while (offset < buffer.Length)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(offset));
                if (read == 0) throw new EndOfStreamException();
                offset += read;
            }
        }

        private static async Task RelayAsync(Stream src, Stream dst, Socket dstSocket)
        {
            try
            {
                await src.CopyToAsync(dst);
                try { dstSocket.Shutdown(SocketShutdown.Send); } catch { }
            }
            catch
            {
            }
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            _listener.Stop();
            try { await _loop; } catch { }
            _cts.Dispose();
        }
    }
}
