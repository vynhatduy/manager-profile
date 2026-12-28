using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ManagerProfile.Core.Browsers;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Vpn;

namespace ManagerProfile.Infrastructure.Vpn;

public sealed class VpnProviderSyncService : IVpnProviderSyncService
{
    private const int MaxZipEntries = 200;
    private const int MaxConfBytes = 256 * 1024;
    private const int MaxMullvadRelaysPerSync = 50;
    private const int UnixFileTypeMask = 0xF000;
    private const int UnixSymlinkType = 0xA000;

    private readonly HttpClient _httpClient;
    private readonly IAppSettingsRepository _settingsRepository;
    private readonly IVpnProviderRepository _providerRepository;
    private readonly IVpnProfileRepository _vpnRepository;
    private readonly ICloudflareWarpProvisioner _warpProvisioner;
    private readonly IVpnConfigParser _parser;

    public VpnProviderSyncService(
        HttpClient httpClient,
        IAppSettingsRepository settingsRepository,
        IVpnProviderRepository providerRepository,
        IVpnProfileRepository vpnRepository,
        ICloudflareWarpProvisioner warpProvisioner,
        IVpnConfigParser? parser = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(settingsRepository);
        ArgumentNullException.ThrowIfNull(providerRepository);
        ArgumentNullException.ThrowIfNull(vpnRepository);
        ArgumentNullException.ThrowIfNull(warpProvisioner);

        _httpClient = httpClient;
        _settingsRepository = settingsRepository;
        _providerRepository = providerRepository;
        _vpnRepository = vpnRepository;
        _warpProvisioner = warpProvisioner;
        _parser = parser ?? VpnConfigParser.Instance;
    }

    public async Task<VpnProviderSyncResult> SyncProviderAsync(
        Guid providerId,
        CancellationToken cancellationToken = default)
    {
        var provider = await _providerRepository.GetByIdAsync(providerId, cancellationToken).ConfigureAwait(false);
        if (provider is null)
        {
            return new VpnProviderSyncResult(
                false, providerId, 0, 0, 0,
                [$"Không tìm thấy nhà cung cấp VPN '{providerId}'."],
                "Không tìm thấy nhà cung cấp VPN.");
        }

        return provider.ProviderType switch
        {
            VpnProviderType.SubscriptionUrl => await SyncSubscriptionUrlAsync(provider, cancellationToken).ConfigureAwait(false),
            VpnProviderType.CloudflareWarp => await SyncCloudflareWarpAsync(provider, cancellationToken).ConfigureAwait(false),
            VpnProviderType.Mullvad => await SyncMullvadAsync(provider, cancellationToken).ConfigureAwait(false),
            VpnProviderType.ProtonVpn => await RecordMessageAsync(
                provider, false, 0, 0, 0, [],
                "ProtonVPN yêu cầu nhập file .conf hoặc .zip tải từ trang tài khoản ProtonVPN."),
            _ => await RecordMessageAsync(
                provider, false, 0, 0, 0, [],
                "Nhà cung cấp thủ công không hỗ trợ đồng bộ tự động."),
        };
    }

    public async Task<VpnProviderSyncResult> ImportProtonVpnFileAsync(
        string filePath,
        string? providerName = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException($"Không tìm thấy file ProtonVPN: '{filePath}'.", filePath);
        }

        await using var stream = File.OpenRead(filePath);
        return await ImportProtonVpnStreamAsync(stream, Path.GetFileName(filePath), providerName, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<VpnProviderSyncResult> ImportProtonVpnStreamAsync(
        Stream stream,
        string fileName,
        string? providerName = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var safeFileName = string.IsNullOrWhiteSpace(fileName) ? "proton.conf" : fileName.Trim();
        var provider = await GetOrCreateProtonProviderAsync(providerName, cancellationToken).ConfigureAwait(false);

        var added = 0;
        var updated = 0;
        var errors = new List<string>();

        try
        {
            if (safeFileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                var virtualRoot = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "mp-proton-zip-virtual-root"));
                using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);

                var processed = 0;
                foreach (var entry in archive.Entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var normalizedName = ValidateZipEntrySafe(entry, virtualRoot);
                    if (string.IsNullOrEmpty(normalizedName) ||
                        normalizedName.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase) ||
                        !normalizedName.EndsWith(".conf", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (++processed > MaxZipEntries)
                    {
                        errors.Add($"Đã dừng tại giới hạn {MaxZipEntries} file .conf trong gói .zip.");
                        break;
                    }

                    if (entry.Length > MaxConfBytes)
                    {
                        errors.Add($"Bỏ qua '{entry.Name}': kích thước vượt quá {MaxConfBytes / 1024} KB.");
                        continue;
                    }

                    await using var entryStream = entry.Open();
                    var content = await ReadUtf8BoundedAsync(entryStream, MaxConfBytes, cancellationToken).ConfigureAwait(false);
                    var baseName = Path.GetFileNameWithoutExtension(entry.Name);

                    var (wasAdded, wasUpdated, error) = await UpsertSingleConfAsync(
                        provider.Id, content, baseName, cancellationToken).ConfigureAwait(false);
                    if (wasAdded) added++;
                    else if (wasUpdated) updated++;
                    else if (error is not null) errors.Add($"{entry.Name}: {error}");
                }
            }
            else
            {
                var content = await ReadUtf8BoundedAsync(stream, MaxConfBytes, cancellationToken).ConfigureAwait(false);
                var baseName = Path.GetFileNameWithoutExtension(safeFileName);
                var (wasAdded, wasUpdated, error) = await UpsertSingleConfAsync(
                    provider.Id, content, baseName, cancellationToken).ConfigureAwait(false);
                if (wasAdded) added++;
                else if (wasUpdated) updated++;
                else if (error is not null) errors.Add(error);
            }
        }
        catch (InvalidDataException ex)
        {
            errors.Add(ex.Message);
            return await RecordMessageAsync(provider, false, added, updated, errors.Count, errors,
                $"Nhập gói ProtonVPN thất bại: {ex.Message}").ConfigureAwait(false);
        }

        var total = added + updated;
        var summary = $"ProtonVPN: đã thêm {added}, cập nhật {updated} máy chủ ({errors.Count} lỗi).";
        return await RecordMessageAsync(provider, total > 0, added, updated, errors.Count, errors, summary)
            .ConfigureAwait(false);
    }

    private async Task<VpnProviderSyncResult> SyncSubscriptionUrlAsync(
        VpnProvider provider,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(provider.SubscriptionUrl))
        {
            return await RecordMessageAsync(
                provider, false, 0, 0, 0, ["Chưa cấu hình Subscription URL."],
                "Chưa cấu hình Subscription URL.").ConfigureAwait(false);
        }

        string rawBody;
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(VpnSafetySettings.DefaultProviderSyncTimeout);

            using var req = new HttpRequestMessage(HttpMethod.Get, provider.SubscriptionUrl.Trim());
            if (!string.IsNullOrWhiteSpace(provider.ApiKeyOrToken))
            {
                req.Headers.TryAddWithoutValidation("Authorization", $"Bearer {provider.ApiKeyOrToken.Trim()}");
            }

            using var res = await _httpClient.SendAsync(req, timeoutCts.Token).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode)
            {
                return await RecordMessageAsync(
                    provider, false, 0, 0, 0, [$"HTTP {(int)res.StatusCode}"],
                    $"Tải Subscription thất bại: máy chủ trả về HTTP {(int)res.StatusCode}.").ConfigureAwait(false);
            }

            rawBody = await res.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return await RecordMessageAsync(
                provider, false, 0, 0, 0, ["timeout"],
                "Hết thời gian chờ tải Subscription URL (15s).").ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return await RecordMessageAsync(
                provider, false, 0, 0, 0, [ex.Message],
                $"Lỗi tải Subscription URL: {ex.Message}").ConfigureAwait(false);
        }

        var decodedText = DecodeSubscriptionPayload(rawBody);
        var bulk = _parser.ParseBulk(decodedText);
        var added = 0;
        var updated = 0;
        var errors = bulk.Errors.Select(e => $"Dòng {e.LineNumber}: {e.Reason}").ToList();

        foreach (var cfg in bulk.ValidConfigs)
        {
            var entity = VpnConfigParser.ToVpnProfile(cfg, notes: $"Đồng bộ từ {provider.Name}");
            entity.ProviderId = provider.Id;
            entity.ExternalId = ComputeExternalId(cfg);

            var (_, inserted) = await _vpnRepository.UpsertByExternalIdAsync(entity, cancellationToken).ConfigureAwait(false);
            if (inserted) added++;
            else updated++;
        }

        var total = added + updated;
        var summary = $"Đồng bộ '{provider.Name}': thêm mới {added}, cập nhật {updated} máy chủ ({errors.Count} dòng lỗi).";
        return await RecordMessageAsync(provider, total > 0 || errors.Count == 0, added, updated, errors.Count, errors, summary)
            .ConfigureAwait(false);
    }

    private async Task<VpnProviderSyncResult> SyncCloudflareWarpAsync(
        VpnProvider provider,
        CancellationToken cancellationToken)
    {
        var result = await _warpProvisioner
            .ProvisionAsync(
                name: null,
                licenseKey: string.IsNullOrWhiteSpace(provider.ApiKeyOrToken) ? null : provider.ApiKeyOrToken.Trim(),
                providerId: provider.Id,
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        if (!result.Success || result.VpnProfile is null)
        {
            var msg = result.ErrorMessage ?? "Không thể tạo cấu hình Cloudflare WARP.";
            return await RecordMessageAsync(provider, false, 0, 0, 1, [msg], msg).ConfigureAwait(false);
        }

        return await RecordMessageAsync(
            provider, true, 1, 0, 0, [],
            $"Đã tạo mới '{result.VpnProfile.Name}' qua Cloudflare WARP.").ConfigureAwait(false);
    }

    private async Task<VpnProviderSyncResult> SyncMullvadAsync(
        VpnProvider provider,
        CancellationToken cancellationToken)
    {
        var accountNumber = new string((provider.ApiKeyOrToken ?? string.Empty).Where(char.IsDigit).ToArray());
        if (string.IsNullOrWhiteSpace(accountNumber))
        {
            return await RecordMessageAsync(
                provider, false, 0, 0, 0, ["Thiếu Mullvad Account Number."],
                "Vui lòng nhập Mullvad Account Number vào ô API Key / Token.").ConfigureAwait(false);
        }

        try
        {
            var wgUrl = await _settingsRepository
                .GetAsync(VpnSafetySettings.MullvadWgApiUrlSettingKey, cancellationToken)
                .ConfigureAwait(false);
            var relaysUrl = await _settingsRepository
                .GetAsync(VpnSafetySettings.MullvadRelaysUrlSettingKey, cancellationToken)
                .ConfigureAwait(false);

            wgUrl = string.IsNullOrWhiteSpace(wgUrl) ? VpnSafetySettings.DefaultMullvadWgApiUrl : wgUrl.Trim();
            relaysUrl = string.IsNullOrWhiteSpace(relaysUrl) ? VpnSafetySettings.DefaultMullvadRelaysUrl : relaysUrl.Trim();

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(VpnSafetySettings.DefaultProviderSyncTimeout);

            var (privateKey, publicKey) = WireGuardKeyGenerator.GenerateKeyPair();
            using var form = new FormUrlEncodedContent(
            [
                new KeyValuePair<string, string>("account", accountNumber),
                new KeyValuePair<string, string>("pubkey", publicKey),
            ]);

            using var regRes = await _httpClient.PostAsync(wgUrl, form, timeoutCts.Token).ConfigureAwait(false);
            var assignedAddresses = (await regRes.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false)).Trim();
            if (!regRes.IsSuccessStatusCode || string.IsNullOrWhiteSpace(assignedAddresses))
            {
                return await RecordMessageAsync(
                    provider, false, 0, 0, 1, [$"HTTP {(int)regRes.StatusCode}"],
                    $"Đăng ký khóa Mullvad thất bại (HTTP {(int)regRes.StatusCode}).").ConfigureAwait(false);
            }

            using var relayRes = await _httpClient.GetAsync(relaysUrl, timeoutCts.Token).ConfigureAwait(false);
            if (!relayRes.IsSuccessStatusCode)
            {
                return await RecordMessageAsync(
                    provider, false, 0, 0, 1, [$"HTTP {(int)relayRes.StatusCode}"],
                    $"Tải danh sách relay Mullvad thất bại (HTTP {(int)relayRes.StatusCode}).").ConfigureAwait(false);
            }

            var relaysJson = await relayRes.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(relaysJson);

            var added = 0;
            var updated = 0;
            var errors = new List<string>();
            var count = 0;

            if (doc.RootElement.TryGetProperty("countries", out var countries) && countries.ValueKind == JsonValueKind.Array)
            {
                foreach (var country in countries.EnumerateArray())
                {
                    var countryCode = country.TryGetProperty("code", out var ccEl) ? ccEl.GetString()?.ToUpperInvariant() : null;
                    if (!country.TryGetProperty("cities", out var cities) || cities.ValueKind != JsonValueKind.Array)
                    {
                        continue;
                    }

                    foreach (var city in cities.EnumerateArray())
                    {
                        if (!city.TryGetProperty("relays", out var relays) || relays.ValueKind != JsonValueKind.Array)
                        {
                            continue;
                        }

                        foreach (var relay in relays.EnumerateArray())
                        {
                            if (count >= MaxMullvadRelaysPerSync)
                            {
                                break;
                            }

                            var hostname = relay.TryGetProperty("hostname", out var hn) ? hn.GetString() : null;
                            var pubKey = relay.TryGetProperty("public_key", out var pk) ? pk.GetString() : null;
                            var ipv4 = relay.TryGetProperty("ipv4_addr_in", out var ipEl) ? ipEl.GetString() : null;
                            if (string.IsNullOrWhiteSpace(hostname) || string.IsNullOrWhiteSpace(pubKey) || string.IsNullOrWhiteSpace(ipv4))
                            {
                                continue;
                            }

                            var name = $"Mullvad {hostname}";
                            var conf = $"""
                                # Name = {name}
                                [Interface]
                                PrivateKey = {privateKey}
                                Address = {assignedAddresses}
                                DNS = 10.64.0.1

                                [Peer]
                                PublicKey = {pubKey}
                                Endpoint = {ipv4}:51820
                                AllowedIPs = 0.0.0.0/0, ::/0
                                """;

                            var parsed = _parser.ParseSingle(conf, name);
                            if (!parsed.Success || parsed.Config is null)
                            {
                                errors.Add($"{hostname}: {parsed.ErrorMessage}");
                                continue;
                            }

                            var entity = VpnConfigParser.ToVpnProfile(parsed.Config, name, "Đồng bộ từ Mullvad");
                            entity.ProviderId = provider.Id;
                            entity.ExternalId = hostname;
                            entity.CountryCode = countryCode;

                            var (_, inserted) = await _vpnRepository.UpsertByExternalIdAsync(entity, cancellationToken).ConfigureAwait(false);
                            if (inserted) added++;
                            else updated++;
                            count++;
                        }
                    }
                }
            }

            var summary = $"Mullvad: thêm mới {added}, cập nhật {updated} relay ({errors.Count} lỗi).";
            return await RecordMessageAsync(provider, added + updated > 0, added, updated, errors.Count, errors, summary)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return await RecordMessageAsync(provider, false, 0, 0, 1, [ex.Message], $"Lỗi đồng bộ Mullvad: {ex.Message}")
                .ConfigureAwait(false);
        }
    }

    private async Task<(bool Added, bool Updated, string? Error)> UpsertSingleConfAsync(
        Guid providerId,
        string content,
        string fallbackName,
        CancellationToken cancellationToken)
    {
        var parsed = _parser.ParseSingle(content, fallbackName);
        if (!parsed.Success || parsed.Config is null)
        {
            return (false, false, parsed.ErrorMessage ?? "File .conf không hợp lệ.");
        }

        var entity = VpnConfigParser.ToVpnProfile(parsed.Config, parsed.Config.Name, "Nhập từ ProtonVPN");
        entity.ProviderId = providerId;
        entity.ExternalId = string.IsNullOrWhiteSpace(fallbackName) ? ComputeExternalId(parsed.Config) : fallbackName.Trim();

        var (_, inserted) = await _vpnRepository.UpsertByExternalIdAsync(entity, cancellationToken).ConfigureAwait(false);
        return (inserted, !inserted, null);
    }

    private async Task<VpnProvider> GetOrCreateProtonProviderAsync(string? providerName, CancellationToken ct)
    {
        var targetName = string.IsNullOrWhiteSpace(providerName) ? "ProtonVPN" : providerName.Trim();
        var all = await _providerRepository.GetAllAsync(ct).ConfigureAwait(false);
        var existing = all.FirstOrDefault(p =>
            p.ProviderType == VpnProviderType.ProtonVpn &&
            string.Equals(p.Name, targetName, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            return existing;
        }

        return await _providerRepository.CreateAsync(new VpnProvider
        {
            Name = targetName,
            ProviderType = VpnProviderType.ProtonVpn,
            AutoSyncEnabled = false,
        }, ct).ConfigureAwait(false);
    }

    private async Task<VpnProviderSyncResult> RecordMessageAsync(
        VpnProvider provider,
        bool success,
        int added,
        int updated,
        int skippedErrors,
        IReadOnlyList<string> errors,
        string summary)
    {
        provider.LastSyncedAtUtc = DateTimeOffset.UtcNow;
        provider.LastSyncStatus = summary;
        if (success)
        {
            provider.SyncedCount = added + updated;
        }

        try
        {
            await _providerRepository.UpdateAsync(provider, CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // Non-fatal metadata update.
        }

        return new VpnProviderSyncResult(success, provider.Id, added, updated, skippedErrors, errors, summary);
    }

    internal static string DecodeSubscriptionPayload(string rawBody)
    {
        if (string.IsNullOrWhiteSpace(rawBody))
        {
            return string.Empty;
        }

        var trimmed = rawBody.TrimStart('\uFEFF').Trim();
        if (trimmed.Contains("vless://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("vmess://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("trojan://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("ss://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("[Interface]", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed;
        }

        var compact = new StringBuilder(trimmed.Length);
        foreach (var ch in trimmed)
        {
            if (char.IsWhiteSpace(ch))
            {
                continue;
            }

            compact.Append(ch switch
            {
                '-' => '+',
                '_' => '/',
                _ => ch,
            });
        }

        var b64 = compact.ToString();
        var rem = b64.Length % 4;
        if (rem == 2) b64 += "==";
        else if (rem == 3) b64 += "=";

        try
        {
            var decodedBytes = Convert.FromBase64String(b64);
            return Encoding.UTF8.GetString(decodedBytes);
        }
        catch
        {
            return trimmed;
        }
    }

    private static string ComputeExternalId(ParsedVpnConfig cfg)
    {
        // Strip fragment (#name) so renaming a label upstream still maps stably to the same node.
        var raw = cfg.RawConfigOrUri.Trim();
        var hashIdx = raw.IndexOf('#');
        if (cfg.Protocol != VpnProtocolType.WireGuard && hashIdx > 0)
        {
            raw = raw[..hashIdx];
        }

        var identity = $"{cfg.Protocol}|{cfg.ServerAddress}|{cfg.ServerPort}|{raw}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(identity));
        return Convert.ToHexString(hash)[..16].ToLowerInvariant();
    }

    private static string ValidateZipEntrySafe(ZipArchiveEntry entry, string virtualRoot)
    {
        var rawName = entry.FullName;
        if (string.IsNullOrWhiteSpace(rawName) || rawName.Contains('\0'))
        {
            throw new InvalidDataException($"Gói .zip chứa tên file không hợp lệ: '{rawName}'.");
        }

        var normalized = rawName.Replace('\\', '/');
        if (normalized.StartsWith('/') || (normalized.Length >= 2 && char.IsAsciiLetter(normalized[0]) && normalized[1] == ':'))
        {
            throw new InvalidDataException($"Phát hiện đường dẫn tuyệt đối không an toàn trong file .zip: '{rawName}'.");
        }

        var unixMode = (entry.ExternalAttributes >> 16) & 0xFFFF;
        if ((unixMode & UnixFileTypeMask) == UnixSymlinkType)
        {
            throw new InvalidDataException($"File .zip chứa symlink không được phép: '{rawName}'.");
        }

        if (normalized.EndsWith('/'))
        {
            return string.Empty;
        }

        var candidate = Path.GetFullPath(Path.Combine(virtualRoot, normalized.Replace('/', Path.DirectorySeparatorChar)));
        if (!CorePathSafety.IsPathInsideDirectory(candidate, virtualRoot))
        {
            throw new InvalidDataException($"Phát hiện lỗ hổng Zip-Slip trong file .zip: '{rawName}'.");
        }

        return normalized;
    }

    private static async Task<string> ReadUtf8BoundedAsync(Stream stream, int maxBytes, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        var buffer = new byte[8192];
        var total = 0;
        while (true)
        {
            var read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
            if (total > maxBytes)
            {
                throw new InvalidDataException($"Nội dung cấu hình vượt quá giới hạn {maxBytes / 1024} KB.");
            }

            ms.Write(buffer, 0, read);
        }

        return Encoding.UTF8.GetString(ms.ToArray());
    }
}
