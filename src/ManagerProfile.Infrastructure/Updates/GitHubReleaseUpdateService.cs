using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Versioning;

namespace ManagerProfile.Infrastructure.Updates;

/// <summary>
/// Checks GitHub Releases API for newer versions of ManagerProfile using an injected <see cref="HttpClient"/>.
/// Never throws on network, rate-limit, timeout, or parse failures.
/// </summary>
public sealed partial class GitHubReleaseUpdateService : IAppUpdateService
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    private readonly HttpClient _httpClient;
    private readonly IAppSettingsRepository? _settingsRepository;
    private readonly string _runtimeRid;

    public GitHubReleaseUpdateService(
        HttpClient httpClient,
        IAppSettingsRepository? settingsRepository = null,
        string? currentVersion = null,
        string? runtimeRidOverride = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        _httpClient = httpClient;
        _settingsRepository = settingsRepository;
        CurrentVersion = NormalizeVersionString(currentVersion ?? ReadAssemblyVersion());
        _runtimeRid = string.IsNullOrWhiteSpace(runtimeRidOverride) ? DetectRuntimeRid() : runtimeRidOverride.Trim().ToLowerInvariant();
    }

    public string CurrentVersion { get; }

    public async Task<AppUpdateCheckResult> CheckForUpdatesAsync(
        string? githubRepoOverride = null,
        CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        var repo = githubRepoOverride?.Trim();

        if (string.IsNullOrWhiteSpace(repo) && _settingsRepository is not null)
        {
            try
            {
                repo = (await _settingsRepository.GetAsync(UpdateSettings.GitHubRepoSettingKey, cancellationToken).ConfigureAwait(false))?.Trim();
            }
            catch
            {
                // Fall back to default repo.
            }
        }

        if (string.IsNullOrWhiteSpace(repo))
        {
            repo = UpdateSettings.DefaultGitHubRepo;
        }

        if (!RepoRegex().IsMatch(repo))
        {
            return Failure($"Tên kho GitHub không hợp lệ: '{repo}' (định dạng chuẩn: owner/repo).", now);
        }

        var endpoint = $"https://api.github.com/repos/{repo}/releases/latest";
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(RequestTimeout);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
            request.Headers.TryAddWithoutValidation("User-Agent", $"ManagerProfile/{CurrentVersion}");
            request.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");

            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                .ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.Forbidden || response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                return Failure("Đã vượt giới hạn gọi GitHub API (rate-limit). Vui lòng thử lại sau.", now);
            }

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return Failure($"Chưa tìm thấy bản phát hành nào tại '{repo}'.", now);
            }

            if (!response.IsSuccessStatusCode)
            {
                return Failure($"GitHub API trả về mã HTTP {(int)response.StatusCode}.", now);
            }

            var json = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var tagName = root.TryGetProperty("tag_name", out var tagEl) && tagEl.ValueKind == JsonValueKind.String
                ? tagEl.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(tagName))
            {
                return Failure("Phản hồi GitHub Releases thiếu trường 'tag_name'.", now);
            }

            var releaseUrl = root.TryGetProperty("html_url", out var urlEl) && urlEl.ValueKind == JsonValueKind.String
                ? urlEl.GetString()
                : $"https://github.com/{repo}/releases/latest";
            var releaseNotes = root.TryGetProperty("body", out var bodyEl) && bodyEl.ValueKind == JsonValueKind.String
                ? bodyEl.GetString()
                : null;

            ReleaseAssetInfo? matchingAsset = null;
            ReleaseAssetInfo? checksumsAsset = null;
            if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
            {
                var assets = new List<ReleaseAssetInfo>();
                foreach (var a in assetsEl.EnumerateArray())
                {
                    var name = a.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String ? nEl.GetString() : null;
                    var dl = a.TryGetProperty("browser_download_url", out var dEl) && dEl.ValueKind == JsonValueKind.String ? dEl.GetString() : null;
                    var size = a.TryGetProperty("size", out var sEl) && sEl.ValueKind == JsonValueKind.Number && sEl.TryGetInt64(out var sz) ? sz : 0L;
                    if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(dl))
                    {
                        assets.Add(new ReleaseAssetInfo(name, dl, size));
                    }
                }

                checksumsAsset = assets.FirstOrDefault(a =>
                    string.Equals(a.Name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase));
                matchingAsset = PickMatchingAsset(assets, _runtimeRid);
            }

            var normalizedLatest = NormalizeVersionString(tagName);
            var isUpdateAvailable = false;
            if (SemVersion.TryParse(CurrentVersion, out var currentSem) && currentSem is not null &&
                SemVersion.TryParse(normalizedLatest, out var latestSem) && latestSem is not null)
            {
                isUpdateAvailable = latestSem.IsNewerThan(currentSem);
            }

            return new AppUpdateCheckResult(
                Success: true,
                IsUpdateAvailable: isUpdateAvailable,
                CurrentVersion: CurrentVersion,
                LatestVersion: normalizedLatest,
                ReleaseUrl: releaseUrl,
                ReleaseNotes: releaseNotes,
                MatchingAsset: matchingAsset,
                ChecksumsAsset: checksumsAsset,
                ErrorMessage: null,
                CheckedAtUtc: now);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Failure("Đã hủy kiểm tra cập nhật.", now);
        }
        catch (OperationCanceledException)
        {
            return Failure("Quá thời gian chờ kết nối GitHub Releases (10s).", now);
        }
        catch (HttpRequestException ex)
        {
            return Failure($"Không thể kết nối GitHub Releases: {ex.Message}", now);
        }
        catch (JsonException ex)
        {
            return Failure($"Dữ liệu phản hồi GitHub Releases không hợp lệ: {ex.Message}", now);
        }
        catch (Exception ex)
        {
            return Failure($"Lỗi kiểm tra cập nhật: {ex.Message}", now);
        }
    }

    private AppUpdateCheckResult Failure(string message, DateTimeOffset checkedAt) =>
        new(
            Success: false,
            IsUpdateAvailable: false,
            CurrentVersion: CurrentVersion,
            LatestVersion: null,
            ReleaseUrl: null,
            ReleaseNotes: null,
            MatchingAsset: null,
            ChecksumsAsset: null,
            ErrorMessage: message,
            CheckedAtUtc: checkedAt);

    private static ReleaseAssetInfo? PickMatchingAsset(IReadOnlyList<ReleaseAssetInfo> assets, string rid)
    {
        var matching = assets
            .Where(a => a.Name.Contains(rid, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        if (matching.Length == 0)
        {
            return null;
        }

        // Prefer primary user installers/bundles per OS.
        return matching.FirstOrDefault(a => a.Name.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase))
               ?? matching.FirstOrDefault(a => a.Name.EndsWith("setup.exe", StringComparison.OrdinalIgnoreCase))
               ?? matching.FirstOrDefault(a => a.Name.EndsWith(".dmg", StringComparison.OrdinalIgnoreCase))
               ?? matching[0];
    }

    private static string ReadAssemblyVersion()
    {
        var assembly = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
        var info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            return info;
        }

        var ver = assembly.GetName().Version;
        return ver is not null ? $"{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}" : "1.0.0";
    }

    private static string NormalizeVersionString(string raw)
    {
        var trimmed = raw.Trim();
        var plus = trimmed.IndexOf('+');
        if (plus >= 0)
        {
            trimmed = trimmed[..plus];
        }

        if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
        {
            trimmed = trimmed[1..];
        }

        return string.IsNullOrWhiteSpace(trimmed) ? "1.0.0" : trimmed;
    }

    private static string DetectRuntimeRid()
    {
        var arch = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64";
        if (OperatingSystem.IsWindows()) return $"win-{arch}";
        if (OperatingSystem.IsMacOS()) return $"osx-{arch}";
        return $"linux-{arch}";
    }

    [GeneratedRegex(@"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$")]
    private static partial Regex RepoRegex();
}
