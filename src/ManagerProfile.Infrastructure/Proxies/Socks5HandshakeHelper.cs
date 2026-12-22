using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ManagerProfile.Infrastructure.Proxies;

internal static class Socks5HandshakeHelper
{
    private const byte SocksVersion = 0x05;
    private const byte AuthNoAuth = 0x00;
    private const byte AuthUsernamePassword = 0x02;
    private const byte AuthNoAcceptable = 0xFF;
    private const byte AuthSubNegotiationVersion = 0x01;
    private const byte CommandConnect = 0x01;
    private const byte AddressTypeIpv4 = 0x01;
    private const byte AddressTypeDomain = 0x03;
    private const byte AddressTypeIpv6 = 0x04;

    public static async Task PerformHandshakeAndConnectAsync(
        Stream stream,
        string targetHost,
        int targetPort,
        string? username,
        string? password,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (string.IsNullOrWhiteSpace(targetHost))
        {
            throw new ArgumentException("Target host cannot be empty.", nameof(targetHost));
        }

        if (targetPort is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(targetPort), targetPort, "Target port must be between 1 and 65535.");
        }

        var hasCredentials = !string.IsNullOrEmpty(username);
        var greeting = hasCredentials
            ? new byte[] { SocksVersion, 0x01, AuthUsernamePassword }
            : new byte[] { SocksVersion, 0x01, AuthNoAuth };

        await stream.WriteAsync(greeting, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);

        var methodReply = new byte[2];
        await ReadExactlyAsync(stream, methodReply, cancellationToken).ConfigureAwait(false);

        if (methodReply[0] != SocksVersion)
        {
            throw new InvalidDataException($"Upstream SOCKS proxy returned unsupported version 0x{methodReply[0]:X2}.");
        }

        if (methodReply[1] == AuthNoAcceptable)
        {
            throw new UnauthorizedAccessException("Upstream SOCKS5 proxy rejected authentication methods.");
        }

        if (methodReply[1] == AuthUsernamePassword)
        {
            if (!hasCredentials)
            {
                throw new UnauthorizedAccessException("Upstream SOCKS5 proxy requires username/password authentication.");
            }

            await PerformUsernamePasswordAuthAsync(stream, username!, password ?? string.Empty, cancellationToken).ConfigureAwait(false);
        }
        else if (methodReply[1] != AuthNoAuth)
        {
            throw new InvalidDataException($"Upstream SOCKS5 proxy selected unsupported auth method 0x{methodReply[1]:X2}.");
        }

        var connectRequest = BuildConnectRequest(targetHost, targetPort);
        await stream.WriteAsync(connectRequest, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);

        var replyHeader = new byte[4];
        await ReadExactlyAsync(stream, replyHeader, cancellationToken).ConfigureAwait(false);

        if (replyHeader[0] != SocksVersion)
        {
            throw new InvalidDataException($"Invalid SOCKS5 connect reply version 0x{replyHeader[0]:X2}.");
        }

        if (replyHeader[1] != 0x00)
        {
            throw new IOException($"Upstream SOCKS5 CONNECT failed with code 0x{replyHeader[1]:X2} ({DescribeReplyCode(replyHeader[1])}).");
        }

        // Drain BND.ADDR + BND.PORT completely so no protocol framing bytes leak into the tunneled stream.
        var trailingBytesToDrain = replyHeader[3] switch
        {
            AddressTypeIpv4 => 4 + 2,
            AddressTypeIpv6 => 16 + 2,
            AddressTypeDomain => await ReadDomainBindLengthAsync(stream, cancellationToken).ConfigureAwait(false) + 2,
            _ => throw new InvalidDataException($"Unsupported SOCKS5 BND address type 0x{replyHeader[3]:X2}."),
        };

        var drainBuffer = new byte[trailingBytesToDrain];
        await ReadExactlyAsync(stream, drainBuffer, cancellationToken).ConfigureAwait(false);
    }

    public static byte[] BuildConnectRequest(string targetHost, int targetPort)
    {
        var portBytes = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(portBytes, checked((ushort)targetPort));

        if (IPAddress.TryParse(targetHost, out var ip))
        {
            var addressBytes = ip.GetAddressBytes();
            var atyp = ip.AddressFamily == AddressFamily.InterNetwork ? AddressTypeIpv4 : AddressTypeIpv6;
            var packet = new byte[4 + addressBytes.Length + 2];
            packet[0] = SocksVersion;
            packet[1] = CommandConnect;
            packet[2] = 0x00;
            packet[3] = atyp;
            Buffer.BlockCopy(addressBytes, 0, packet, 4, addressBytes.Length);
            Buffer.BlockCopy(portBytes, 0, packet, 4 + addressBytes.Length, 2);
            return packet;
        }

        // DNS leak prevention: ALWAYS send domain hostnames with ATYP = 0x03 instead of resolving locally.
        var domainBytes = Encoding.ASCII.GetBytes(targetHost);
        if (domainBytes.Length is < 1 or > 255)
        {
            throw new ArgumentException($"SOCKS5 domain hostname length must be between 1 and 255 bytes: '{targetHost}'.", nameof(targetHost));
        }

        var domainPacket = new byte[4 + 1 + domainBytes.Length + 2];
        domainPacket[0] = SocksVersion;
        domainPacket[1] = CommandConnect;
        domainPacket[2] = 0x00;
        domainPacket[3] = AddressTypeDomain;
        domainPacket[4] = (byte)domainBytes.Length;
        Buffer.BlockCopy(domainBytes, 0, domainPacket, 5, domainBytes.Length);
        Buffer.BlockCopy(portBytes, 0, domainPacket, 5 + domainBytes.Length, 2);
        return domainPacket;
    }

    private static async Task PerformUsernamePasswordAuthAsync(
        Stream stream,
        string username,
        string password,
        CancellationToken cancellationToken)
    {
        var userBytes = Encoding.UTF8.GetBytes(username);
        var passBytes = Encoding.UTF8.GetBytes(password);

        if (userBytes.Length > 255 || passBytes.Length > 255)
        {
            throw new ArgumentException("SOCKS5 username and password must each be at most 255 UTF-8 bytes.");
        }

        var authPacket = new byte[3 + userBytes.Length + passBytes.Length];
        authPacket[0] = AuthSubNegotiationVersion;
        authPacket[1] = (byte)userBytes.Length;
        Buffer.BlockCopy(userBytes, 0, authPacket, 2, userBytes.Length);
        authPacket[2 + userBytes.Length] = (byte)passBytes.Length;
        Buffer.BlockCopy(passBytes, 0, authPacket, 3 + userBytes.Length, passBytes.Length);

        await stream.WriteAsync(authPacket, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);

        var authReply = new byte[2];
        await ReadExactlyAsync(stream, authReply, cancellationToken).ConfigureAwait(false);

        if (authReply[0] != AuthSubNegotiationVersion || authReply[1] != 0x00)
        {
            throw new UnauthorizedAccessException($"Upstream SOCKS5 authentication failed (status 0x{authReply[1]:X2}).");
        }
    }

    private static async Task<int> ReadDomainBindLengthAsync(Stream stream, CancellationToken cancellationToken)
    {
        var lengthByte = new byte[1];
        await ReadExactlyAsync(stream, lengthByte, cancellationToken).ConfigureAwait(false);
        return lengthByte[0];
    }

    private static async Task ReadExactlyAsync(Stream stream, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer[offset..], cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                throw new EndOfStreamException("Upstream SOCKS5 proxy closed the connection unexpectedly.");
            }

            offset += read;
        }
    }

    private static string DescribeReplyCode(byte code) => code switch
    {
        0x01 => "general SOCKS server failure",
        0x02 => "connection not allowed by ruleset",
        0x03 => "network unreachable",
        0x04 => "host unreachable",
        0x05 => "connection refused",
        0x06 => "TTL expired",
        0x07 => "command not supported",
        0x08 => "address type not supported",
        _ => "unknown error",
    };
}
