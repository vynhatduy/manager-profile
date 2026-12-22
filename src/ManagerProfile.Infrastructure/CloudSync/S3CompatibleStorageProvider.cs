using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Xml.Linq;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Infrastructure.CloudSync;

public sealed class S3CompatibleStorageProvider : ICloudStorageProvider
{
    private const string ServiceName = "s3";

    private readonly CloudSyncSettings _settings;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly Func<DateTimeOffset> _utcNow;

    public S3CompatibleStorageProvider(
        CloudSyncSettings settings,
        HttpClient? httpClient = null,
        Func<DateTimeOffset>? utcNow = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.ProviderKind != CloudStorageProviderKind.S3Compatible)
        {
            throw new ArgumentException($"Expected S3Compatible provider settings, got '{settings.ProviderKind}'.", nameof(settings));
        }

        var errors = settings.Validate(requireEnabled: false);
        if (errors.Count > 0)
        {
            throw new ArgumentException($"Invalid S3 settings: {string.Join(" ", errors)}", nameof(settings));
        }

        _settings = settings.Clone();
        _ownsHttpClient = httpClient is null;
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public CloudStorageProviderKind ProviderKind => CloudStorageProviderKind.S3Compatible;

    public async Task PutObjectAsync(
        string key,
        Stream content,
        string contentType,
        IReadOnlyDictionary<string, string>? metadata = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(content);

        var fullKey = CombineKeyPrefix(_settings.S3KeyPrefix, key);
        var uri = BuildObjectUri(fullKey);

        string payloadHash;
        Stream uploadStream;
        string? tempFilePath = null;
        var disposeStream = false;

        if (content.CanSeek)
        {
            var startPos = content.Position;
            payloadHash = Convert.ToHexString(await SHA256.HashDataAsync(content, cancellationToken).ConfigureAwait(false)).ToLowerInvariant();
            content.Position = startPos;
            uploadStream = content;
        }
        else
        {
            tempFilePath = Path.Combine(Path.GetTempPath(), $"mp-s3-put-{Guid.NewGuid():N}");
            await using (var fs = new FileStream(tempFilePath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                await content.CopyToAsync(fs, cancellationToken).ConfigureAwait(false);
            }

            await using (var hashStream = File.OpenRead(tempFilePath))
            {
                payloadHash = Convert.ToHexString(await SHA256.HashDataAsync(hashStream, cancellationToken).ConfigureAwait(false)).ToLowerInvariant();
            }

            uploadStream = new FileStream(tempFilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
            disposeStream = true;
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Put, uri);
            request.Content = new StreamContent(uploadStream);
            var effectiveContentType = string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType;
            request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(effectiveContentType);

            var signedHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (metadata is not null)
            {
                foreach (var pair in metadata)
                {
                    if (!string.IsNullOrWhiteSpace(pair.Key))
                    {
                        var metaKey = pair.Key.StartsWith("x-amz-meta-", StringComparison.OrdinalIgnoreCase)
                            ? pair.Key.ToLowerInvariant()
                            : $"x-amz-meta-{pair.Key.Trim().ToLowerInvariant()}";
                        signedHeaders[metaKey] = pair.Value ?? string.Empty;
                    }
                }
            }

            AwsSigV4Signer.ApplyToRequest(
                request,
                _settings.S3Region.Trim(),
                ServiceName,
                _settings.S3AccessKeyId.Trim(),
                _settings.S3SecretAccessKey,
                _utcNow(),
                payloadHash,
                signedHeaders,
                _settings.S3SessionToken);

            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            await EnsureSuccessAsync(response, $"PutObject '{fullKey}'", cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (disposeStream)
            {
                await uploadStream.DisposeAsync().ConfigureAwait(false);
            }

            if (tempFilePath is not null)
            {
                try { File.Delete(tempFilePath); } catch { }
            }
        }
    }

    public async Task<bool> GetObjectAsync(
        string key,
        Stream destination,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(destination);

        var fullKey = CombineKeyPrefix(_settings.S3KeyPrefix, key);
        var uri = BuildObjectUri(fullKey);

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        AwsSigV4Signer.ApplyToRequest(
            request,
            _settings.S3Region.Trim(),
            ServiceName,
            _settings.S3AccessKeyId.Trim(),
            _settings.S3SecretAccessKey,
            _utcNow(),
            AwsSigV4Signer.EmptyPayloadSha256,
            sessionToken: _settings.S3SessionToken);

        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }

        await EnsureSuccessAsync(response, $"GetObject '{fullKey}'", cancellationToken).ConfigureAwait(false);
        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await body.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<CloudObjectInfo?> HeadObjectAsync(
        string key,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        var fullKey = CombineKeyPrefix(_settings.S3KeyPrefix, key);
        var uri = BuildObjectUri(fullKey);

        using var request = new HttpRequestMessage(HttpMethod.Head, uri);
        AwsSigV4Signer.ApplyToRequest(
            request,
            _settings.S3Region.Trim(),
            ServiceName,
            _settings.S3AccessKeyId.Trim(),
            _settings.S3SecretAccessKey,
            _utcNow(),
            AwsSigV4Signer.EmptyPayloadSha256,
            sessionToken: _settings.S3SessionToken);

        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        await EnsureSuccessAsync(response, $"HeadObject '{fullKey}'", cancellationToken).ConfigureAwait(false);

        var length = response.Content.Headers.ContentLength ?? 0;
        var lastModified = response.Content.Headers.LastModified;
        var etag = response.Headers.ETag?.Tag?.Trim('"');
        return new CloudObjectInfo(StripKeyPrefix(_settings.S3KeyPrefix, fullKey), length, lastModified, etag);
    }

    public async Task<bool> DeleteObjectAsync(
        string key,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        var fullKey = CombineKeyPrefix(_settings.S3KeyPrefix, key);
        var uri = BuildObjectUri(fullKey);

        using var request = new HttpRequestMessage(HttpMethod.Delete, uri);
        AwsSigV4Signer.ApplyToRequest(
            request,
            _settings.S3Region.Trim(),
            ServiceName,
            _settings.S3AccessKeyId.Trim(),
            _settings.S3SecretAccessKey,
            _utcNow(),
            AwsSigV4Signer.EmptyPayloadSha256,
            sessionToken: _settings.S3SessionToken);

        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }

        await EnsureSuccessAsync(response, $"DeleteObject '{fullKey}'", cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<IReadOnlyList<CloudObjectInfo>> ListObjectsAsync(
        string prefix,
        CancellationToken cancellationToken = default)
    {
        return await ListObjectsInternalAsync(prefix, maxKeys: null, cancellationToken).ConfigureAwait(false);
    }

    public async Task<CloudConnectionTestResult> TestConnectionAsync(CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var sample = await ListObjectsInternalAsync(string.Empty, maxKeys: 1, cancellationToken).ConfigureAwait(false);
            sw.Stop();
            return new CloudConnectionTestResult(
                true,
                $"Connected to S3 bucket '{_settings.S3Bucket}' ({sw.ElapsedMilliseconds} ms).",
                sw.ElapsedMilliseconds,
                sample.Count);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new CloudConnectionTestResult(false, $"S3 connection failed: {ex.Message}", sw.ElapsedMilliseconds);
        }
    }

    private async Task<IReadOnlyList<CloudObjectInfo>> ListObjectsInternalAsync(
        string prefix,
        int? maxKeys,
        CancellationToken cancellationToken)
    {
        var fullPrefix = CombineKeyPrefix(_settings.S3KeyPrefix, prefix ?? string.Empty);
        var results = new List<CloudObjectInfo>();
        string? continuationToken = null;

        do
        {
            var queryParts = new List<string> { "list-type=2" };
            if (!string.IsNullOrEmpty(fullPrefix))
            {
                queryParts.Add($"prefix={AwsSigV4Signer.UriEncode(fullPrefix, encodeSlash: true)}");
            }

            if (maxKeys.HasValue)
            {
                queryParts.Add($"max-keys={maxKeys.Value}");
            }

            if (!string.IsNullOrEmpty(continuationToken))
            {
                queryParts.Add($"continuation-token={AwsSigV4Signer.UriEncode(continuationToken, encodeSlash: true)}");
            }

            var uri = BuildBucketUri(string.Join('&', queryParts));
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            AwsSigV4Signer.ApplyToRequest(
                request,
                _settings.S3Region.Trim(),
                ServiceName,
                _settings.S3AccessKeyId.Trim(),
                _settings.S3SecretAccessKey,
                _utcNow(),
                AwsSigV4Signer.EmptyPayloadSha256,
                sessionToken: _settings.S3SessionToken);

            using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            await EnsureSuccessAsync(response, "ListObjectsV2", cancellationToken).ConfigureAwait(false);

            var xml = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var doc = XDocument.Parse(xml);
            var root = doc.Root;
            if (root is null)
            {
                break;
            }

            foreach (var contentElement in root.Elements().Where(e => e.Name.LocalName == "Contents"))
            {
                var keyVal = contentElement.Elements().FirstOrDefault(e => e.Name.LocalName == "Key")?.Value;
                if (string.IsNullOrEmpty(keyVal))
                {
                    continue;
                }

                var sizeText = contentElement.Elements().FirstOrDefault(e => e.Name.LocalName == "Size")?.Value;
                _ = long.TryParse(sizeText, out var size);

                var lmText = contentElement.Elements().FirstOrDefault(e => e.Name.LocalName == "LastModified")?.Value;
                DateTimeOffset? lastMod = DateTimeOffset.TryParse(lmText, out var parsedDate) ? parsedDate : null;

                var etag = contentElement.Elements().FirstOrDefault(e => e.Name.LocalName == "ETag")?.Value?.Trim('"');
                results.Add(new CloudObjectInfo(StripKeyPrefix(_settings.S3KeyPrefix, keyVal), size, lastMod, etag));
            }

            if (maxKeys.HasValue)
            {
                break;
            }

            var truncatedText = root.Elements().FirstOrDefault(e => e.Name.LocalName == "IsTruncated")?.Value;
            var isTruncated = string.Equals(truncatedText, "true", StringComparison.OrdinalIgnoreCase);
            continuationToken = isTruncated
                ? root.Elements().FirstOrDefault(e => e.Name.LocalName == "NextContinuationToken")?.Value
                : null;
        }
        while (!string.IsNullOrEmpty(continuationToken));

        return results;
    }

    private Uri BuildBucketUri(string query)
    {
        var baseUri = new Uri(_settings.S3Endpoint.Trim().TrimEnd('/') + "/");
        var bucket = _settings.S3Bucket.Trim();
        var builder = new UriBuilder(baseUri);

        if (_settings.S3UsePathStyle)
        {
            var basePath = builder.Path.TrimEnd('/');
            builder.Path = $"{basePath}/{AwsSigV4Signer.UriEncode(bucket, encodeSlash: true)}";
        }
        else
        {
            builder.Host = $"{bucket}.{builder.Host}";
        }

        builder.Query = query;
        return builder.Uri;
    }

    private Uri BuildObjectUri(string fullKey)
    {
        var baseUri = new Uri(_settings.S3Endpoint.Trim().TrimEnd('/') + "/");
        var bucket = _settings.S3Bucket.Trim();
        var encodedKey = string.Join(
            '/',
            fullKey.Split('/', StringSplitOptions.RemoveEmptyEntries)
                .Select(seg => AwsSigV4Signer.UriEncode(seg, encodeSlash: true)));

        var builder = new UriBuilder(baseUri);
        var basePath = builder.Path.TrimEnd('/');
        if (_settings.S3UsePathStyle)
        {
            builder.Path = $"{basePath}/{AwsSigV4Signer.UriEncode(bucket, encodeSlash: true)}/{encodedKey}";
        }
        else
        {
            builder.Host = $"{bucket}.{builder.Host}";
            builder.Path = $"{basePath}/{encodedKey}";
        }

        return builder.Uri;
    }

    private static string CombineKeyPrefix(string prefix, string key)
    {
        var cleanPrefix = NormalizeKey(prefix);
        var cleanKey = NormalizeKey(key);
        if (string.IsNullOrEmpty(cleanPrefix))
        {
            return cleanKey;
        }

        if (string.IsNullOrEmpty(cleanKey))
        {
            return cleanPrefix;
        }

        return $"{cleanPrefix}/{cleanKey}";
    }

    private static string StripKeyPrefix(string prefix, string fullKey)
    {
        var cleanPrefix = NormalizeKey(prefix);
        var cleanFull = NormalizeKey(fullKey);
        if (string.IsNullOrEmpty(cleanPrefix))
        {
            return cleanFull;
        }

        var prefixWithSlash = cleanPrefix + "/";
        return cleanFull.StartsWith(prefixWithSlash, StringComparison.Ordinal)
            ? cleanFull[prefixWithSlash.Length..]
            : cleanFull;
    }

    internal static string NormalizeKey(string rawKey)
    {
        if (string.IsNullOrWhiteSpace(rawKey))
        {
            return string.Empty;
        }

        if (rawKey.Contains('\0'))
        {
            throw new ArgumentException($"Object key contains null byte: '{rawKey}'.");
        }

        var normalized = rawKey.Replace('\\', '/').Trim().Trim('/');
        if (string.IsNullOrEmpty(normalized))
        {
            return string.Empty;
        }

        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(s => s is ".." or "."))
        {
            throw new ArgumentException($"Object key contains invalid traversal segment: '{rawKey}'.");
        }

        return string.Join('/', segments);
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, string operation, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        string body = string.Empty;
        try
        {
            body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (body.Length > 400)
            {
                body = body[..400];
            }
        }
        catch
        {
            // Ignore body read error.
        }

        throw new HttpRequestException(
            $"S3 {operation} failed with HTTP {(int)response.StatusCode} ({response.ReasonPhrase}). {body}".Trim(),
            null,
            response.StatusCode);
    }

    public ValueTask DisposeAsync()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }

        return ValueTask.CompletedTask;
    }
}
