using System.Text.Json;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Infrastructure.Phones;

public sealed class PhoneAppCatalogService : IPhoneAppCatalogService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private static readonly IReadOnlyList<PhoneAppCatalogItem> DefaultCatalog =
    [
        new(
            AppId: "cromite",
            PackageId: "org.cromite.cromite",
            DisplayName: "Cromite (Chromium x86_64)",
            Category: "Browser",
            RequiresArmTranslation: false,
            SupportsDirectDownload: true,
            SourceNote: "Khuyên dùng thay Chrome trên Redroid x86_64 — tải trực tiếp từ GitHub Releases.",
            Versions:
            [
                new("latest", 1, "x86_64", "https://github.com/uazo/cromite/releases/latest/download/x64_ChromePublic.apk", null, "Latest", 132.0, SupportsDirectDownload: true),
                new("arm64-latest", 0, "arm64-v8a", "https://github.com/uazo/cromite/releases/latest/download/arm64_ChromePublic.apk", null, "Latest", 132.0, SupportsDirectDownload: true),
                new("local", -1, "universal", "", null, "Offline", 132.0, SupportsDirectDownload: false),
            ]),
        new(
            AppId: "fdroid",
            PackageId: "org.fdroid.fdroid",
            DisplayName: "F-Droid",
            Category: "Store",
            RequiresArmTranslation: false,
            SupportsDirectDownload: true,
            SourceNote: "Kho ứng dụng mã nguồn mở — tải trực tiếp chính thức từ f-droid.org.",
            Versions:
            [
                new("latest", 1022050, "universal", "https://f-droid.org/F-Droid.apk", null, "Latest", 12.1, SupportsDirectDownload: true),
                new("1.21.1", 1021051, "universal", "", null, "2024-11-28", 11.8, SupportsDirectDownload: false),
                new("1.20.0", 1020050, "universal", "", null, "2024-09-12", 11.5, SupportsDirectDownload: false),
            ]),
        new(
            AppId: "aurora-store",
            PackageId: "com.aurora.store",
            DisplayName: "Aurora Store",
            Category: "Store",
            RequiresArmTranslation: false,
            SupportsDirectDownload: true,
            SourceNote: "Kho cài Chrome / Facebook / TikTok trực tiếp từ Google Play — tải trực tiếp từ auroraoss.com.",
            Versions:
            [
                new("4.8.6", 78, "universal", "https://auroraoss.com/downloads/AuroraStore/Release/AuroraStore-4.8.6.apk", null, "Latest", 8.6, SupportsDirectDownload: true),
                new("4.8.5", 77, "universal", "https://auroraoss.com/downloads/AuroraStore/Release/AuroraStore-4.8.5.apk", null, "2026-01-10", 8.5, SupportsDirectDownload: true),
                new("4.7.5", 72, "universal", "https://auroraoss.com/downloads/AuroraStore/Release/AuroraStore-4.7.5.apk", null, "2025-09-18", 8.4, SupportsDirectDownload: true),
            ]),
        new(
            AppId: "apkpure",
            PackageId: "com.apkpure.aegon",
            DisplayName: "APKPure",
            Category: "Store",
            RequiresArmTranslation: false,
            SupportsDirectDownload: true,
            SourceNote: "Tải trực tiếp từ d.apkpure.com (nếu bị Cloudflare chặn sẽ tự từ chối lưu rác và báo rõ).",
            Versions:
            [
                new("latest", 3203801, "universal", "https://d.apkpure.com/custom/com.apkpure.aegon-latest.apk", null, "Latest", 16.4, SupportsDirectDownload: true),
                new("3.20.33", 3203301, "universal", "", null, "2024-11-21", 16.1, SupportsDirectDownload: false),
                new("3.20.28", 3202801, "universal", "", null, "2024-10-30", 15.9, SupportsDirectDownload: false),
            ]),
        new(
            AppId: "telegram",
            PackageId: "org.telegram.messenger",
            DisplayName: "Telegram",
            Category: "Messaging",
            RequiresArmTranslation: false,
            SupportsDirectDownload: true,
            SourceNote: "Tải trực tiếp chính thức từ telegram.org.",
            Versions:
            [
                new("latest", 55110, "universal", "https://telegram.org/dl/android/apk", null, "Latest", 64.2, SupportsDirectDownload: true),
                new("11.4.2", 54120, "universal", "", null, "2024-11-29", 63.6, SupportsDirectDownload: false),
                new("11.3.4", 53340, "universal", "", null, "2024-11-10", 62.9, SupportsDirectDownload: false),
            ]),
        new(
            AppId: "chrome",
            PackageId: "com.android.chrome",
            DisplayName: "Google Chrome",
            Category: "Google",
            RequiresArmTranslation: false,
            SupportsDirectDownload: false,
            SourceNote: "Google không cấp direct link .apk cố định. Chép .apk/.xapk vào kho chung, chọn file cục bộ hoặc cài qua Aurora Store.",
            Versions:
            [
                new("131.0.6778.200", 677820004, "x86_64", "", null, "2024-12-12", 142.5, SupportsDirectDownload: false),
                new("131.0.6778.135", 677813504, "x86_64", "", null, "2024-11-28", 141.8, SupportsDirectDownload: false),
                new("130.0.6723.106", 672310604, "x86_64", "", null, "2024-11-05", 139.2, SupportsDirectDownload: false),
            ]),
        new(
            AppId: "facebook",
            PackageId: "com.facebook.katana",
            DisplayName: "Facebook",
            Category: "Social",
            RequiresArmTranslation: true,
            SupportsDirectDownload: false,
            SourceNote: "Không có direct link .apk cố định & cần ARM (libndk_translation). Chép .apk/.xapk vào kho chung hoặc cài qua Aurora Store.",
            Versions:
            [
                new("493.0.0.48.108", 493004810, "arm64-v8a", "", null, "2024-12-18", 128.4, SupportsDirectDownload: false),
                new("492.0.0.57.109", 492005710, "arm64-v8a", "", null, "2024-12-05", 126.9, SupportsDirectDownload: false),
                new("491.0.0.58.111", 491005811, "arm64-v8a", "", null, "2024-11-22", 125.7, SupportsDirectDownload: false),
            ]),
        new(
            AppId: "tiktok",
            PackageId: "com.zhiliaoapp.musically",
            DisplayName: "TikTok",
            Category: "Social",
            RequiresArmTranslation: true,
            SupportsDirectDownload: false,
            SourceNote: "Không có direct link .apk cố định & cần ARM (libndk_translation). Chép .apk/.xapk vào kho chung hoặc cài qua Aurora Store.",
            Versions:
            [
                new("37.8.4", 2023708040, "arm64-v8a", "", null, "2024-12-19", 184.0, SupportsDirectDownload: false),
                new("37.7.3", 2023707030, "arm64-v8a", "", null, "2024-12-04", 182.6, SupportsDirectDownload: false),
                new("37.6.2", 2023706020, "arm64-v8a", "", null, "2024-11-19", 180.9, SupportsDirectDownload: false),
            ]),
        new(
            AppId: "instagram",
            PackageId: "com.instagram.android",
            DisplayName: "Instagram",
            Category: "Social",
            RequiresArmTranslation: true,
            SupportsDirectDownload: false,
            SourceNote: "Không có direct link .apk cố định & cần ARM (libndk_translation). Chép .apk/.xapk vào kho chung hoặc cài qua Aurora Store.",
            Versions:
            [
                new("361.0.0.46.88", 361004688, "arm64-v8a", "", null, "2024-12-17", 94.3, SupportsDirectDownload: false),
                new("360.0.0.52.92", 360005292, "arm64-v8a", "", null, "2024-12-03", 92.8, SupportsDirectDownload: false),
                new("359.0.0.47.89", 359004789, "arm64-v8a", "", null, "2024-11-20", 91.5, SupportsDirectDownload: false),
            ]),
        new(
            AppId: "shopee",
            PackageId: "com.shopee.vn",
            DisplayName: "Shopee",
            Category: "Shopping",
            RequiresArmTranslation: true,
            SupportsDirectDownload: false,
            SourceNote: "Không có direct link .apk cố định & cần ARM (libndk_translation). Chép .apk/.xapk vào kho chung hoặc cài qua Aurora Store.",
            Versions:
            [
                new("3.39.18", 33918, "arm64-v8a", "", null, "2024-12-16", 118.5, SupportsDirectDownload: false),
                new("3.38.22", 33822, "arm64-v8a", "", null, "2024-12-01", 116.8, SupportsDirectDownload: false),
                new("3.37.15", 33715, "arm64-v8a", "", null, "2024-11-14", 115.2, SupportsDirectDownload: false),
            ]),
        new(
            AppId: "zalo",
            PackageId: "com.zing.zalo",
            DisplayName: "Zalo",
            Category: "Messaging",
            RequiresArmTranslation: true,
            SupportsDirectDownload: false,
            SourceNote: "Không có direct link .apk cố định & cần ARM (libndk_translation). Chép .apk/.xapk vào kho chung hoặc cài qua Aurora Store.",
            Versions:
            [
                new("24.12.01", 241201, "arm64-v8a", "", null, "2024-12-14", 102.4, SupportsDirectDownload: false),
                new("24.11.02", 241102, "arm64-v8a", "", null, "2024-11-26", 101.0, SupportsDirectDownload: false),
                new("24.10.03", 241003, "arm64-v8a", "", null, "2024-11-02", 99.6, SupportsDirectDownload: false),
            ]),
    ];

    private readonly IAppSettingsRepository? _settingsRepository;

    public PhoneAppCatalogService(IAppSettingsRepository? settingsRepository = null)
    {
        _settingsRepository = settingsRepository;
    }

    public async Task<IReadOnlyList<PhoneAppCatalogItem>> GetCatalogAsync(CancellationToken cancellationToken = default)
    {
        if (_settingsRepository is not null)
        {
            var rawOverride = await _settingsRepository
                .GetAsync(IPhoneAppCatalogService.CatalogOverrideSettingKey, cancellationToken)
                .ConfigureAwait(false);

            if (!string.IsNullOrWhiteSpace(rawOverride))
            {
                try
                {
                    var custom = JsonSerializer.Deserialize<PhoneAppCatalogItem[]>(rawOverride, JsonOptions);
                    if (custom is { Length: > 0 })
                    {
                        return custom;
                    }
                }
                catch
                {
                    // Fall back safely to default catalog when override JSON is malformed.
                }
            }
        }

        return DefaultCatalog;
    }
}
