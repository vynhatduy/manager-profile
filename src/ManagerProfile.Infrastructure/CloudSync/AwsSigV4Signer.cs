using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace ManagerProfile.Infrastructure.CloudSync;

internal sealed record SigV4SigningResult(
    string AmzDate,
    string DateStamp,
    string PayloadSha256,
    string CanonicalRequest,
    string StringToSign,
    string SignedHeaders,
    string Signature,
    string AuthorizationHeader);

internal static class AwsSigV4Signer
{
    public const string Algorithm = "AWS4-HMAC-SHA256";
    public const string EmptyPayloadSha256 = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

    public static SigV4SigningResult Sign(
        string method,
        Uri requestUri,
        string region,
        string service,
        string accessKeyId,
        string secretAccessKey,
        DateTimeOffset timestampUtc,
        string payloadSha256,
        IReadOnlyDictionary<string, string>? extraHeaders = null,
        string? sessionToken = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        ArgumentNullException.ThrowIfNull(requestUri);
        ArgumentException.ThrowIfNullOrWhiteSpace(region);
        ArgumentException.ThrowIfNullOrWhiteSpace(service);
        ArgumentException.ThrowIfNullOrWhiteSpace(accessKeyId);
        ArgumentException.ThrowIfNullOrWhiteSpace(secretAccessKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(payloadSha256);

        var utc = timestampUtc.ToUniversalTime();
        var amzDate = utc.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var dateStamp = utc.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var normalizedPayloadHash = payloadSha256.Trim().ToLowerInvariant();

        var host = requestUri.IsDefaultPort
            ? requestUri.Host
            : $"{requestUri.Host}:{requestUri.Port}";

        var headers = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["host"] = NormalizeHeaderValue(host),
            ["x-amz-content-sha256"] = normalizedPayloadHash,
            ["x-amz-date"] = amzDate,
        };

        if (!string.IsNullOrWhiteSpace(sessionToken))
        {
            headers["x-amz-security-token"] = NormalizeHeaderValue(sessionToken);
        }

        if (extraHeaders is not null)
        {
            foreach (var pair in extraHeaders)
            {
                if (string.IsNullOrWhiteSpace(pair.Key))
                {
                    continue;
                }

                var lowerKey = pair.Key.Trim().ToLowerInvariant();
                if (lowerKey is "authorization")
                {
                    continue;
                }

                headers[lowerKey] = NormalizeHeaderValue(pair.Value ?? string.Empty);
            }
        }

        var canonicalUri = BuildCanonicalUri(requestUri.AbsolutePath);
        var canonicalQuery = BuildCanonicalQueryString(requestUri.Query);

        var canonicalHeadersBuilder = new StringBuilder();
        var signedHeaderNames = new List<string>(headers.Count);
        foreach (var pair in headers)
        {
            canonicalHeadersBuilder.Append(pair.Key).Append(':').Append(pair.Value).Append('\n');
            signedHeaderNames.Add(pair.Key);
        }

        var signedHeaders = string.Join(';', signedHeaderNames);
        var canonicalRequest = string.Join(
            '\n',
            method.Trim().ToUpperInvariant(),
            canonicalUri,
            canonicalQuery,
            canonicalHeadersBuilder.ToString(),
            signedHeaders,
            normalizedPayloadHash);

        var credentialScope = $"{dateStamp}/{region}/{service}/aws4_request";
        var hashedCanonicalRequest = Sha256Hex(canonicalRequest);
        var stringToSign = string.Join(
            '\n',
            Algorithm,
            amzDate,
            credentialScope,
            hashedCanonicalRequest);

        var signingKey = DeriveSigningKey(secretAccessKey, dateStamp, region, service);
        var signature = HmacSha256Hex(signingKey, stringToSign);
        var authHeader = $"{Algorithm} Credential={accessKeyId}/{credentialScope}, SignedHeaders={signedHeaders}, Signature={signature}";

        return new SigV4SigningResult(
            AmzDate: amzDate,
            DateStamp: dateStamp,
            PayloadSha256: normalizedPayloadHash,
            CanonicalRequest: canonicalRequest,
            StringToSign: stringToSign,
            SignedHeaders: signedHeaders,
            Signature: signature,
            AuthorizationHeader: authHeader);
    }

    public static void ApplyToRequest(
        HttpRequestMessage request,
        string region,
        string service,
        string accessKeyId,
        string secretAccessKey,
        DateTimeOffset timestampUtc,
        string payloadSha256,
        IReadOnlyDictionary<string, string>? extraSignedHeaders = null,
        string? sessionToken = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.RequestUri is null)
        {
            throw new InvalidOperationException("HTTP request URI must be set before signing.");
        }

        var result = Sign(
            request.Method.Method,
            request.RequestUri,
            region,
            service,
            accessKeyId,
            secretAccessKey,
            timestampUtc,
            payloadSha256,
            extraSignedHeaders,
            sessionToken);

        request.Headers.TryAddWithoutValidation("x-amz-date", result.AmzDate);
        request.Headers.TryAddWithoutValidation("x-amz-content-sha256", result.PayloadSha256);

        if (!string.IsNullOrWhiteSpace(sessionToken))
        {
            request.Headers.TryAddWithoutValidation("x-amz-security-token", NormalizeHeaderValue(sessionToken));
        }

        if (extraSignedHeaders is not null)
        {
            foreach (var pair in extraSignedHeaders)
            {
                if (string.IsNullOrWhiteSpace(pair.Key) ||
                    string.Equals(pair.Key, "host", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(pair.Key, "content-type", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                request.Headers.TryAddWithoutValidation(pair.Key.Trim().ToLowerInvariant(), NormalizeHeaderValue(pair.Value ?? string.Empty));
            }
        }

        request.Headers.TryAddWithoutValidation("Authorization", result.AuthorizationHeader);
    }

    public static string BuildCanonicalUri(string absolutePath)
    {
        if (string.IsNullOrEmpty(absolutePath) || absolutePath == "/")
        {
            return "/";
        }

        var rawSegments = absolutePath.Split('/');
        var encodedSegments = new string[rawSegments.Length];
        for (var i = 0; i < rawSegments.Length; i++)
        {
            encodedSegments[i] = UriEncode(Uri.UnescapeDataString(rawSegments[i]), encodeSlash: true);
        }

        var result = string.Join('/', encodedSegments);
        return result.StartsWith('/') ? result : "/" + result;
    }

    public static string BuildCanonicalQueryString(string query)
    {
        if (string.IsNullOrEmpty(query))
        {
            return string.Empty;
        }

        var trimmed = query.StartsWith('?') ? query[1..] : query;
        if (string.IsNullOrEmpty(trimmed))
        {
            return string.Empty;
        }

        var pairs = new List<(string Key, string Value)>();
        foreach (var rawPart in trimmed.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eqIndex = rawPart.IndexOf('=');
            string rawKey;
            string rawValue;
            if (eqIndex < 0)
            {
                rawKey = rawPart;
                rawValue = string.Empty;
            }
            else
            {
                rawKey = rawPart[..eqIndex];
                rawValue = rawPart[(eqIndex + 1)..];
            }

            var decodedKey = Uri.UnescapeDataString(rawKey.Replace("+", "%20", StringComparison.Ordinal));
            var decodedValue = Uri.UnescapeDataString(rawValue.Replace("+", "%20", StringComparison.Ordinal));
            pairs.Add((UriEncode(decodedKey, encodeSlash: true), UriEncode(decodedValue, encodeSlash: true)));
        }

        pairs.Sort((a, b) =>
        {
            var keyCmp = string.CompareOrdinal(a.Key, b.Key);
            return keyCmp != 0 ? keyCmp : string.CompareOrdinal(a.Value, b.Value);
        });

        var sb = new StringBuilder();
        for (var i = 0; i < pairs.Count; i++)
        {
            if (i > 0)
            {
                sb.Append('&');
            }

            sb.Append(pairs[i].Key).Append('=').Append(pairs[i].Value);
        }

        return sb.ToString();
    }

    public static string UriEncode(string value, bool encodeSlash)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var bytes = Encoding.UTF8.GetBytes(value);
        var sb = new StringBuilder(bytes.Length);
        foreach (var b in bytes)
        {
            var isUnreserved =
                (b >= 'A' && b <= 'Z') ||
                (b >= 'a' && b <= 'z') ||
                (b >= '0' && b <= '9') ||
                b == '_' || b == '-' || b == '~' || b == '.';

            if (isUnreserved || (b == '/' && !encodeSlash))
            {
                sb.Append((char)b);
            }
            else
            {
                sb.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
        }

        return sb.ToString();
    }

    public static string Sha256Hex(string text)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static byte[] DeriveSigningKey(string secretAccessKey, string dateStamp, string region, string service)
    {
        var kSecret = Encoding.UTF8.GetBytes("AWS4" + secretAccessKey);
        var kDate = HmacSha256(kSecret, dateStamp);
        var kRegion = HmacSha256(kDate, region);
        var kService = HmacSha256(kRegion, service);
        return HmacSha256(kService, "aws4_request");
    }

    private static byte[] HmacSha256(byte[] key, string data)
    {
        using var hmac = new HMACSHA256(key);
        return hmac.ComputeHash(Encoding.UTF8.GetBytes(data));
    }

    private static string HmacSha256Hex(byte[] key, string data) =>
        Convert.ToHexString(HmacSha256(key, data)).ToLowerInvariant();

    private static string NormalizeHeaderValue(string value)
    {
        var trimmed = value.Trim();
        var sb = new StringBuilder(trimmed.Length);
        var prevSpace = false;
        foreach (var ch in trimmed)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!prevSpace)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
            }
            else
            {
                sb.Append(ch);
                prevSpace = false;
            }
        }

        return sb.ToString();
    }
}
