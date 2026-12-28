using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Vpn;

namespace ManagerProfile.Infrastructure.Vpn;

public sealed class CloudflareWarpProvisioner : ICloudflareWarpProvisioner
{
    private readonly HttpClient _httpClient;
    private readonly IAppSettingsRepository _settingsRepository;
    private readonly IVpnProfileRepository _vpnRepository;
    private readonly IVpnConfigParser _parser;

    public CloudflareWarpProvisioner(
        HttpClient httpClient,
        IAppSettingsRepository settingsRepository,
        IVpnProfileRepository vpnRepository,
        IVpnConfigParser? parser = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(settingsRepository);
        ArgumentNullException.ThrowIfNull(vpnRepository);

        _httpClient = httpClient;
        _settingsRepository = settingsRepository;
        _vpnRepository = vpnRepository;
        _parser = parser ?? VpnConfigParser.Instance;
    }

    public async Task<VpnProvisionResult> ProvisionAsync(
        string? name = null,
        string? licenseKey = null,
        Guid? providerId = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var configuredUrl = await _settingsRepository
                .GetAsync(VpnSafetySettings.WarpApiUrlSettingKey, cancellationToken)
                .ConfigureAwait(false);
            var regUrl = string.IsNullOrWhiteSpace(configuredUrl)
                ? VpnSafetySettings.DefaultWarpApiUrl
                : configuredUrl.Trim().TrimEnd('/');

            var (privateKey, publicKey) = WireGuardKeyGenerator.GenerateKeyPair();
            var installId = GenerateRandomAlphaNumeric(22);

            var payload = new
            {
                key = publicKey,
                install_id = installId,
                fcm_token = $"{installId}:APA91b{GenerateRandomAlphaNumeric(32)}",
                tos = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
                model = "PC",
                serial_number = installId,
                locale = "en_US",
            };

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(VpnSafetySettings.DefaultProviderSyncTimeout);

            using var regRequest = new HttpRequestMessage(HttpMethod.Post, regUrl)
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
            };
            regRequest.Headers.TryAddWithoutValidation("User-Agent", "okhttp/3.12.1");
            regRequest.Headers.TryAddWithoutValidation("CF-Client-Version", "a-6.11-2223");

            using var regResponse = await _httpClient.SendAsync(regRequest, timeoutCts.Token).ConfigureAwait(false);
            var regBody = await regResponse.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            if (!regResponse.IsSuccessStatusCode)
            {
                return new VpnProvisionResult(
                    false,
                    null,
                    null,
                    $"Cloudflare WARP trả về HTTP {(int)regResponse.StatusCode}: {Truncate(regBody, 240)}");
            }

            using var doc = JsonDocument.Parse(regBody);
            var root = doc.RootElement;

            var deviceId = ReadString(root, "id");
            var token = ReadString(root, "token");

            if (!string.IsNullOrWhiteSpace(licenseKey))
            {
                if (string.IsNullOrWhiteSpace(deviceId) || string.IsNullOrWhiteSpace(token))
                {
                    return new VpnProvisionResult(
                        false,
                        null,
                        deviceId,
                        "Phản hồi Cloudflare WARP thiếu id/token để gắn WARP+ License Key.");
                }

                var accountUrl = $"{regUrl}/{Uri.EscapeDataString(deviceId)}/account";
                using var licenseReq = new HttpRequestMessage(HttpMethod.Put, accountUrl)
                {
                    Content = new StringContent(
                        JsonSerializer.Serialize(new { license = licenseKey.Trim() }),
                        Encoding.UTF8,
                        "application/json"),
                };
                licenseReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                licenseReq.Headers.TryAddWithoutValidation("User-Agent", "okhttp/3.12.1");
                licenseReq.Headers.TryAddWithoutValidation("CF-Client-Version", "a-6.11-2223");

                using var licenseRes = await _httpClient.SendAsync(licenseReq, timeoutCts.Token).ConfigureAwait(false);
                var licenseBody = await licenseRes.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
                if (!licenseRes.IsSuccessStatusCode)
                {
                    return new VpnProvisionResult(
                        false,
                        null,
                        deviceId,
                        $"Không áp dụng được WARP+ License Key (HTTP {(int)licenseRes.StatusCode}): {Truncate(licenseBody, 240)}");
                }
            }

            if (!root.TryGetProperty("config", out var configEl) || configEl.ValueKind != JsonValueKind.Object)
            {
                return new VpnProvisionResult(false, null, deviceId, "Phản hồi Cloudflare WARP thiếu trường 'config'.");
            }

            var peerPublicKey = ExtractPeerPublicKey(configEl);
            if (string.IsNullOrWhiteSpace(peerPublicKey))
            {
                return new VpnProvisionResult(false, null, deviceId, "Phản hồi Cloudflare WARP thiếu config.peers[0].public_key.");
            }

            var endpointHostPort = ExtractEndpointHostPort(configEl);
            var (addrV4, addrV6) = ExtractInterfaceAddresses(configEl);
            if (string.IsNullOrWhiteSpace(addrV4))
            {
                return new VpnProvisionResult(false, null, deviceId, "Phản hồi Cloudflare WARP thiếu config.interface.addresses.v4.");
            }

            var reservedText = ExtractReservedString(configEl);
            var displayName = await ResolveDisplayNameAsync(name, cancellationToken).ConfigureAwait(false);

            var addresses = string.IsNullOrWhiteSpace(addrV6)
                ? EnsureCidr(addrV4, "/32")
                : $"{EnsureCidr(addrV4, "/32")}, {EnsureCidr(addrV6, "/128")}";

            var confBuilder = new StringBuilder();
            confBuilder.AppendLine($"# Name = {displayName}");
            confBuilder.AppendLine("[Interface]");
            confBuilder.AppendLine($"PrivateKey = {privateKey}");
            confBuilder.AppendLine($"Address = {addresses}");
            confBuilder.AppendLine("DNS = 1.1.1.1");
            confBuilder.AppendLine("MTU = 1280");
            confBuilder.AppendLine();
            confBuilder.AppendLine("[Peer]");
            confBuilder.AppendLine($"PublicKey = {peerPublicKey}");
            confBuilder.AppendLine($"Endpoint = {endpointHostPort}");
            confBuilder.AppendLine("AllowedIPs = 0.0.0.0/0, ::/0");
            if (!string.IsNullOrWhiteSpace(reservedText))
            {
                confBuilder.AppendLine($"Reserved = {reservedText}");
            }

            var rawConf = confBuilder.ToString().TrimEnd();
            var parsed = _parser.ParseSingle(rawConf, displayName);
            if (!parsed.Success || parsed.Config is null)
            {
                return new VpnProvisionResult(false, null, deviceId, $"Cấu hình WARP sinh ra không hợp lệ: {parsed.ErrorMessage}");
            }

            var entity = VpnConfigParser.ToVpnProfile(parsed.Config, displayName, "Tự tạo qua Cloudflare WARP");
            entity.ProviderId = providerId;
            entity.ExternalId = string.IsNullOrWhiteSpace(deviceId) ? null : deviceId;

            await _vpnRepository.CreateAsync(entity, cancellationToken).ConfigureAwait(false);
            return new VpnProvisionResult(true, entity, deviceId, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return new VpnProvisionResult(false, null, null, "Hết thời gian chờ kết nối tới Cloudflare WARP (15s).");
        }
        catch (Exception ex)
        {
            return new VpnProvisionResult(false, null, null, $"Tạo Cloudflare WARP thất bại: {ex.Message}");
        }
    }

    private async Task<string> ResolveDisplayNameAsync(string? requestedName, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(requestedName))
        {
            return requestedName.Trim();
        }

        var existing = await _vpnRepository.GetAllAsync(ct).ConfigureAwait(false);
        var warpCount = existing.Count(v => v.Name.StartsWith("Cloudflare WARP", StringComparison.OrdinalIgnoreCase));
        return $"Cloudflare WARP #{warpCount + 1:00}";
    }

    private static string? ExtractPeerPublicKey(JsonElement configEl)
    {
        if (!configEl.TryGetProperty("peers", out var peersEl) ||
            peersEl.ValueKind != JsonValueKind.Array ||
            peersEl.GetArrayLength() == 0)
        {
            return null;
        }

        return ReadString(peersEl[0], "public_key");
    }

    private static string ExtractEndpointHostPort(JsonElement configEl)
    {
        const string fallback = "162.159.192.1:2408";
        if (!configEl.TryGetProperty("peers", out var peersEl) ||
            peersEl.ValueKind != JsonValueKind.Array ||
            peersEl.GetArrayLength() == 0)
        {
            return fallback;
        }

        var peer = peersEl[0];
        if (!peer.TryGetProperty("endpoint", out var epEl) || epEl.ValueKind != JsonValueKind.Object)
        {
            return fallback;
        }

        var rawV4 = ReadString(epEl, "v4");
        var rawHost = ReadString(epEl, "host");

        var hasNormalizedHost = TryNormalizeEndpointHostPort(rawHost, 2408, out var normalizedHost);
        var preferredPort = hasNormalizedHost && VpnConfigParser.TryParseHostPort(normalizedHost, out _, out var hostPort)
            ? hostPort
            : 2408;

        // Prefer IPv4 literal endpoint so WireGuard connects directly without pre-tunnel DNS resolution.
        if (TryNormalizeEndpointHostPort(rawV4, preferredPort, out var normalizedV4))
        {
            return normalizedV4;
        }

        return hasNormalizedHost ? normalizedHost : fallback;
    }

    private static bool TryNormalizeEndpointHostPort(string? raw, int defaultPort, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var candidate = raw.Trim();
        if (candidate.EndsWith(":0", StringComparison.Ordinal))
        {
            candidate = $"{candidate[..^2]}:{defaultPort}";
        }
        else if (!VpnConfigParser.TryParseHostPort(candidate, out _, out _))
        {
            if (candidate.StartsWith('[') && candidate.EndsWith(']'))
            {
                candidate = $"{candidate}:{defaultPort}";
            }
            else if (!candidate.Contains(':', StringComparison.Ordinal))
            {
                candidate = $"{candidate}:{defaultPort}";
            }
            else if (!candidate.StartsWith('[') && candidate.IndexOf(':') != candidate.LastIndexOf(':'))
            {
                candidate = $"[{candidate}]:{defaultPort}";
            }
        }

        if (VpnConfigParser.TryParseHostPort(candidate, out _, out _))
        {
            normalized = candidate;
            return true;
        }

        return false;
    }

    private static (string? V4, string? V6) ExtractInterfaceAddresses(JsonElement configEl)
    {
        if (!configEl.TryGetProperty("interface", out var ifaceEl) ||
            ifaceEl.ValueKind != JsonValueKind.Object ||
            !ifaceEl.TryGetProperty("addresses", out var addrEl) ||
            addrEl.ValueKind != JsonValueKind.Object)
        {
            return (null, null);
        }

        return (ReadString(addrEl, "v4"), ReadString(addrEl, "v6"));
    }

    private static string? ExtractReservedString(JsonElement configEl)
    {
        var clientId = ReadString(configEl, "client_id");
        if (string.IsNullOrWhiteSpace(clientId))
        {
            return null;
        }

        try
        {
            var normalized = clientId.Trim().Replace('-', '+').Replace('_', '/');
            var rem = normalized.Length % 4;
            if (rem == 2) normalized += "==";
            else if (rem == 3) normalized += "=";

            var bytes = Convert.FromBase64String(normalized);
            if (bytes.Length == 3)
            {
                return $"{bytes[0]}, {bytes[1]}, {bytes[2]}";
            }
        }
        catch
        {
        }

        return null;
    }

    private static string EnsureCidr(string ip, string defaultSuffix) =>
        ip.Contains('/', StringComparison.Ordinal) ? ip.Trim() : ip.Trim() + defaultSuffix;

    private static string? ReadString(JsonElement obj, string propName) =>
        obj.TryGetProperty(propName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static string GenerateRandomAlphaNumeric(int length)
    {
        const string alphabet = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
        var bytes = RandomNumberGenerator.GetBytes(length);
        var chars = new char[length];
        for (var i = 0; i < length; i++)
        {
            chars[i] = alphabet[bytes[i] % alphabet.Length];
        }

        return new string(chars);
    }

    private static string Truncate(string text, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var trimmed = text.Trim();
        return trimmed.Length <= maxLen ? trimmed : trimmed[..maxLen] + "...";
    }
}
