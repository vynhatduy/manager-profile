using System.Globalization;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;

namespace ManagerProfile.Core.Proxies;

public sealed record ProxyBulkParseError(int LineNumber, string RawLine, string Reason);

public sealed record ProxyBulkParseResult(
    IReadOnlyList<ProxyServer> ValidProxies,
    IReadOnlyList<ProxyBulkParseError> Errors);

public static class ProxyBulkParser
{
    public static ProxyBulkParseResult Parse(string? multilineText)
    {
        var valid = new List<ProxyServer>();
        var errors = new List<ProxyBulkParseError>();

        if (string.IsNullOrWhiteSpace(multilineText))
        {
            return new ProxyBulkParseResult(valid, errors);
        }

        var lines = multilineText.Split(["\r\n", "\n", "\r"], StringSplitOptions.None);
        for (var i = 0; i < lines.Length; i++)
        {
            var lineNumber = i + 1;
            var raw = lines[i].Trim();
            if (string.IsNullOrEmpty(raw) || raw.StartsWith('#'))
            {
                continue;
            }

            if (TryParseLine(raw, out var proxy, out var error))
            {
                valid.Add(proxy!);
            }
            else
            {
                errors.Add(new ProxyBulkParseError(lineNumber, raw, error!));
            }
        }

        return new ProxyBulkParseResult(valid, errors);
    }

    public static bool TryParseLine(string line, out ProxyServer? proxy, out string? error)
    {
        proxy = null;
        error = null;

        if (string.IsNullOrWhiteSpace(line))
        {
            error = "Dòng trống.";
            return false;
        }

        // Accepted forms: IP:Port, IP:Port:Tài khoản:Mật khẩu (HTTP mặc định),
        // type://ip:port:user:pass and type://user:pass@ip:port.
        var sepIndex = line.IndexOf("://", StringComparison.Ordinal);
        var proxyType = ProxyType.Http;
        string body;
        if (sepIndex > 0)
        {
            var scheme = line[..sepIndex].Trim().ToLowerInvariant();
            if (!TryParseScheme(scheme, out proxyType))
            {
                error = $"Loại Proxy '{scheme}' không được hỗ trợ (chỉ http, https, socks5).";
                return false;
            }

            body = line[(sepIndex + 3)..].Trim();
        }
        else
        {
            body = line.Trim();
        }

        if (string.IsNullOrEmpty(body))
        {
            error = "Thiếu host và cổng Proxy.";
            return false;
        }

        // Strip trailing slash if caller pasted a URL-style proxy string.
        var slashIndex = body.IndexOf('/');
        if (slashIndex >= 0)
        {
            body = body[..slashIndex];
        }

        string host;
        int port;
        string? username = null;
        string? password = null;

        var atIndex = body.LastIndexOf('@');
        if (atIndex >= 0)
        {
            // Format: type://user:pass@ip:port
            var credsPart = body[..atIndex];
            var hostPortPart = body[(atIndex + 1)..];
            if (!TryParseHostAndPort(hostPortPart, out host, out port, out _, out error))
            {
                return false;
            }

            if (!string.IsNullOrEmpty(credsPart))
            {
                var colon = credsPart.IndexOf(':');
                if (colon >= 0)
                {
                    username = UnescapeSafe(credsPart[..colon]);
                    password = UnescapeSafe(credsPart[(colon + 1)..]);
                }
                else
                {
                    username = UnescapeSafe(credsPart);
                }
            }
        }
        else
        {
            // Format: type://ip:port or type://ip:port:user:pass
            if (!TryParseHostAndPort(body, out host, out port, out var remainder, out error))
            {
                return false;
            }

            if (!string.IsNullOrEmpty(remainder))
            {
                var colon = remainder.IndexOf(':');
                if (colon < 0)
                {
                    error = "Thông tin xác thực chưa đủ (cần IP:Port:Tài khoản:Mật khẩu).";
                    return false;
                }

                username = remainder[..colon];
                password = remainder[(colon + 1)..];
            }
        }

        proxy = new ProxyServer
        {
            Name = $"{proxyType} {host}:{port}",
            ProxyType = proxyType,
            Host = host,
            Port = port,
            Username = string.IsNullOrEmpty(username) ? null : username,
            Password = string.IsNullOrEmpty(password) ? null : password,
            Status = ProxyStatus.Unknown,
        };

        return true;
    }

    /// <summary>
    /// Formats a proxy as <c>type://host:port:user:pass</c> or <c>type://host:port</c> (IPv6 hosts are bracketed).
    /// Returns empty string for null or Direct proxies.
    /// </summary>
    public static string Format(ProxyServer? proxy)
    {
        if (proxy is null || proxy.ProxyType == ProxyType.Direct || string.IsNullOrWhiteSpace(proxy.Host))
        {
            return string.Empty;
        }

        var scheme = proxy.ProxyType switch
        {
            ProxyType.Https => "https",
            ProxyType.Socks5 => "socks5",
            _ => "http",
        };

        var host = proxy.Host.Contains(':') && !proxy.Host.StartsWith('[')
            ? $"[{proxy.Host}]"
            : proxy.Host;

        if (!string.IsNullOrEmpty(proxy.Username))
        {
            return $"{scheme}://{host}:{proxy.Port.ToString(CultureInfo.InvariantCulture)}:{proxy.Username}:{proxy.Password ?? string.Empty}";
        }

        return $"{scheme}://{host}:{proxy.Port.ToString(CultureInfo.InvariantCulture)}";
    }

    private static bool TryParseScheme(string scheme, out ProxyType proxyType)
    {
        switch (scheme)
        {
            case "http":
                proxyType = ProxyType.Http;
                return true;
            case "https":
                proxyType = ProxyType.Https;
                return true;
            case "socks5":
                proxyType = ProxyType.Socks5;
                return true;
            default:
                proxyType = ProxyType.Http;
                return false;
        }
    }

    private static bool TryParseHostAndPort(
        string input,
        out string host,
        out int port,
        out string? remainderAfterPort,
        out string? error)
    {
        host = string.Empty;
        port = 0;
        remainderAfterPort = null;
        error = null;

        if (string.IsNullOrWhiteSpace(input))
        {
            error = "Thiếu host và cổng.";
            return false;
        }

        string afterHost;
        if (input.StartsWith('['))
        {
            var closeBracket = input.IndexOf(']');
            if (closeBracket <= 1 || closeBracket + 1 >= input.Length || input[closeBracket + 1] != ':')
            {
                error = "Ký hiệu IPv6 không hợp lệ (cần [host]:port).";
                return false;
            }

            host = input[1..closeBracket].Trim();
            afterHost = input[(closeBracket + 2)..];
        }
        else
        {
            var colon = input.IndexOf(':');
            if (colon <= 0 || colon + 1 >= input.Length)
            {
                error = "Thiếu cổng (cần host:port).";
                return false;
            }

            host = input[..colon].Trim();
            afterHost = input[(colon + 1)..];
        }

        if (string.IsNullOrWhiteSpace(host))
        {
            error = "Host không được để trống.";
            return false;
        }

        var nextColon = afterHost.IndexOf(':');
        string portText;
        if (nextColon >= 0)
        {
            portText = afterHost[..nextColon];
            remainderAfterPort = afterHost[(nextColon + 1)..];
        }
        else
        {
            portText = afterHost;
        }

        if (!int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out port) ||
            port < 1 || port > 65535)
        {
            error = $"Cổng '{portText}' không hợp lệ (phải từ 1–65535).";
            return false;
        }

        return true;
    }

    private static string UnescapeSafe(string value)
    {
        try
        {
            return Uri.UnescapeDataString(value);
        }
        catch
        {
            return value;
        }
    }
}
