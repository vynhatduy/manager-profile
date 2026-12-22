using System.Text;

namespace ManagerProfile.Infrastructure.Proxies;

internal sealed record HttpHeadResult(byte[] HeaderBytes, byte[] LeftoverBytes, string HeaderText);

internal sealed record ParsedHttpProxyRequest(
    string Method,
    string RequestTarget,
    string HttpVersion,
    string TargetHost,
    int TargetPort,
    string OriginFormTarget,
    IReadOnlyList<KeyValuePair<string, string>> Headers)
{
    public bool IsConnect => string.Equals(Method, "CONNECT", StringComparison.OrdinalIgnoreCase);
}

internal static class HttpProxyProtocolHelper
{
    private static readonly byte[] HeaderTerminator = "\r\n\r\n"u8.ToArray();

    public static async Task<HttpHeadResult?> ReadHttpHeadAsync(
        Stream stream,
        int maxHeaderBytes,
        CancellationToken cancellationToken)
    {
        var buffer = new List<byte>(1024);
        var temp = new byte[4096];
        var previousCount = 0;

        while (true)
        {
            var searchStart = Math.Max(0, previousCount - 3);
            var endIndex = FindTerminator(buffer, searchStart);
            if (endIndex >= 0)
            {
                var headerLength = endIndex + HeaderTerminator.Length;
                var headerBytes = buffer.GetRange(0, headerLength).ToArray();
                var leftoverLength = buffer.Count - headerLength;
                var leftoverBytes = leftoverLength > 0 ? buffer.GetRange(headerLength, leftoverLength).ToArray() : [];
                var headerText = Encoding.ASCII.GetString(headerBytes, 0, endIndex);
                return new HttpHeadResult(headerBytes, leftoverBytes, headerText);
            }

            if (buffer.Count >= maxHeaderBytes)
            {
                throw new InvalidDataException($"HTTP header exceeded maximum allowed size of {maxHeaderBytes} bytes.");
            }

            var toRead = Math.Min(temp.Length, maxHeaderBytes - buffer.Count);
            var read = await stream.ReadAsync(temp.AsMemory(0, toRead), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return null;
            }

            previousCount = buffer.Count;
            for (var i = 0; i < read; i++)
            {
                buffer.Add(temp[i]);
            }
        }
    }

    public static ParsedHttpProxyRequest ParseRequest(string headerText)
    {
        var lines = headerText.Split("\r\n", StringSplitOptions.None);
        if (lines.Length == 0 || string.IsNullOrWhiteSpace(lines[0]))
        {
            throw new InvalidDataException("HTTP request line is empty.");
        }

        var requestParts = lines[0].Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (requestParts.Length != 3)
        {
            throw new InvalidDataException($"Malformed HTTP request line: '{lines[0]}'.");
        }

        var method = requestParts[0];
        var target = requestParts[1];
        var version = requestParts[2];

        var headers = new List<KeyValuePair<string, string>>(Math.Max(0, lines.Length - 1));
        string? hostHeader = null;

        for (var i = 1; i < lines.Length; i++)
        {
            var colon = lines[i].IndexOf(':');
            if (colon <= 0)
            {
                continue;
            }

            var key = lines[i][..colon].Trim();
            var value = lines[i][(colon + 1)..].Trim();
            headers.Add(new KeyValuePair<string, string>(key, value));

            if (string.Equals(key, "Host", StringComparison.OrdinalIgnoreCase))
            {
                hostHeader = value;
            }
        }

        if (string.Equals(method, "CONNECT", StringComparison.OrdinalIgnoreCase))
        {
            var (connectHost, connectPort) = ParseHostPort(target, defaultPort: 443);
            return new ParsedHttpProxyRequest(method, target, version, connectHost, connectPort, target, headers);
        }

        if (Uri.TryCreate(target, UriKind.Absolute, out var absoluteUri) &&
            (absoluteUri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) ||
             absoluteUri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)))
        {
            var originTarget = string.IsNullOrEmpty(absoluteUri.PathAndQuery) ? "/" : absoluteUri.PathAndQuery;
            return new ParsedHttpProxyRequest(
                method,
                target,
                version,
                absoluteUri.Host,
                absoluteUri.Port > 0 ? absoluteUri.Port : (absoluteUri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) ? 443 : 80),
                originTarget,
                headers);
        }

        if (string.IsNullOrWhiteSpace(hostHeader))
        {
            throw new InvalidDataException("HTTP request is missing both an absolute URI and a Host header.");
        }

        var (host, port) = ParseHostPort(hostHeader, defaultPort: 80);
        return new ParsedHttpProxyRequest(method, target, version, host, port, target, headers);
    }

    public static (string Host, int Port) ParseHostPort(string authority, int defaultPort)
    {
        if (string.IsNullOrWhiteSpace(authority))
        {
            throw new InvalidDataException("Target host/port cannot be empty.");
        }

        var trimmed = authority.Trim();
        string host;
        int port = defaultPort;

        if (trimmed.StartsWith('['))
        {
            var closeBracket = trimmed.IndexOf(']');
            if (closeBracket <= 1)
            {
                throw new InvalidDataException($"Invalid IPv6 host literal: '{authority}'.");
            }

            host = trimmed[1..closeBracket];
            var remainder = trimmed[(closeBracket + 1)..];
            if (remainder.StartsWith(':'))
            {
                port = ParsePort(remainder[1..], authority);
            }
            else if (remainder.Length > 0)
            {
                throw new InvalidDataException($"Invalid authority suffix: '{authority}'.");
            }
        }
        else
        {
            var lastColon = trimmed.LastIndexOf(':');
            if (lastColon > 0 && trimmed.IndexOf(':') == lastColon)
            {
                host = trimmed[..lastColon];
                port = ParsePort(trimmed[(lastColon + 1)..], authority);
            }
            else
            {
                host = trimmed;
            }
        }

        if (string.IsNullOrWhiteSpace(host))
        {
            throw new InvalidDataException($"Target host is empty in '{authority}'.");
        }

        return (host, port);
    }

    public static int ParseResponseStatusCode(string headerText)
    {
        var lineEnd = headerText.IndexOf("\r\n", StringComparison.Ordinal);
        var statusLine = lineEnd >= 0 ? headerText[..lineEnd] : headerText;
        var parts = statusLine.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !int.TryParse(parts[1], out var code))
        {
            throw new InvalidDataException($"Malformed HTTP status line from upstream proxy: '{statusLine}'.");
        }

        return code;
    }

    public static byte[] BuildConnectRequest(string targetHost, int targetPort, string? username, string? password)
    {
        var authority = FormatAuthority(targetHost, targetPort);
        var sb = new StringBuilder();
        sb.Append($"CONNECT {authority} HTTP/1.1\r\n");
        sb.Append($"Host: {authority}\r\n");
        AppendBasicProxyAuthIfPresent(sb, username, password);
        sb.Append("Proxy-Connection: keep-alive\r\n\r\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }

    public static byte[] RewritePlainHttpRequest(
        ParsedHttpProxyRequest request,
        bool useOriginForm,
        string? upstreamUsername,
        string? upstreamPassword)
    {
        var sb = new StringBuilder();
        var target = useOriginForm ? request.OriginFormTarget : request.RequestTarget;
        sb.Append(request.Method).Append(' ').Append(target).Append(' ').Append(request.HttpVersion).Append("\r\n");

        var hasConnection = false;
        foreach (var header in request.Headers)
        {
            if (string.Equals(header.Key, "Proxy-Authorization", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(header.Key, "Proxy-Connection", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (string.Equals(header.Key, "Connection", StringComparison.OrdinalIgnoreCase))
            {
                hasConnection = true;
                sb.Append("Connection: close\r\n");
                continue;
            }

            sb.Append(header.Key).Append(": ").Append(header.Value).Append("\r\n");
        }

        if (!hasConnection)
        {
            sb.Append("Connection: close\r\n");
        }

        if (!useOriginForm)
        {
            AppendBasicProxyAuthIfPresent(sb, upstreamUsername, upstreamPassword);
        }

        sb.Append("\r\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }

    public static byte[] BuildHttpErrorResponse(int statusCode, string reasonPhrase, string message, string? proxyErrorCode = null)
    {
        var bodyBytes = Encoding.UTF8.GetBytes(message);
        var sb = new StringBuilder();
        sb.Append($"HTTP/1.1 {statusCode} {reasonPhrase}\r\n");
        sb.Append("Content-Type: text/plain; charset=utf-8\r\n");
        sb.Append($"Content-Length: {bodyBytes.Length}\r\n");
        if (!string.IsNullOrWhiteSpace(proxyErrorCode))
        {
            sb.Append($"X-ManagerProfile-Proxy-Error: {proxyErrorCode}\r\n");
        }

        sb.Append("Connection: close\r\n\r\n");
        var headerBytes = Encoding.ASCII.GetBytes(sb.ToString());
        var combined = new byte[headerBytes.Length + bodyBytes.Length];
        Buffer.BlockCopy(headerBytes, 0, combined, 0, headerBytes.Length);
        Buffer.BlockCopy(bodyBytes, 0, combined, headerBytes.Length, bodyBytes.Length);
        return combined;
    }

    public static string FormatAuthority(string host, int port) =>
        host.Contains(':') && !host.StartsWith('[') ? $"[{host}]:{port}" : $"{host}:{port}";

    private static void AppendBasicProxyAuthIfPresent(StringBuilder sb, string? username, string? password)
    {
        if (string.IsNullOrEmpty(username))
        {
            return;
        }

        var raw = Encoding.UTF8.GetBytes($"{username}:{password ?? string.Empty}");
        var encoded = Convert.ToBase64String(raw);
        sb.Append($"Proxy-Authorization: Basic {encoded}\r\n");
    }

    private static int ParsePort(string rawPort, string authority)
    {
        if (!int.TryParse(rawPort, out var port) || port < 1 || port > 65535)
        {
            throw new InvalidDataException($"Invalid port in authority '{authority}'.");
        }

        return port;
    }

    private static int FindTerminator(List<byte> buffer, int startIndex)
    {
        for (var i = startIndex; i <= buffer.Count - HeaderTerminator.Length; i++)
        {
            if (buffer[i] == '\r' &&
                buffer[i + 1] == '\n' &&
                buffer[i + 2] == '\r' &&
                buffer[i + 3] == '\n')
            {
                return i;
            }
        }

        return -1;
    }
}
