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
            AppId: "chrome",
            PackageId: "com.android.chrome",
            DisplayName: "Google Chrome",
            Category: "Google",
            RequiresArmTranslation: false,
            Versions:
            [
                new("131.0.6778.200", 677820004, "x86_64", "https://mirror.managerprofile.local/apks/com.android.chrome/131.0.6778.200/app.apk", null, "2024-12-12", 142.5),
                new("131.0.6778.135", 677813504, "x86_64", "https://mirror.managerprofile.local/apks/com.android.chrome/131.0.6778.135/app.apk", null, "2024-11-28", 141.8),
                new("130.0.6723.106", 672310604, "x86_64", "https://mirror.managerprofile.local/apks/com.android.chrome/130.0.6723.106/app.apk", null, "2024-11-05", 139.2),
            ]),
        new(
            AppId: "apkpure",
            PackageId: "com.apkpure.aegon",
            DisplayName: "APKPure",
            Category: "Store",
            RequiresArmTranslation: false,
            Versions:
            [
                new("3.20.38", 3203801, "universal", "https://mirror.managerprofile.local/apks/com.apkpure.aegon/3.20.38/app.apk", null, "2024-12-10", 16.4),
                new("3.20.33", 3203301, "universal", "https://mirror.managerprofile.local/apks/com.apkpure.aegon/3.20.33/app.apk", null, "2024-11-21", 16.1),
                new("3.20.28", 3202801, "universal", "https://mirror.managerprofile.local/apks/com.apkpure.aegon/3.20.28/app.apk", null, "2024-10-30", 15.9),
            ]),
        new(
            AppId: "aurora-store",
            PackageId: "com.aurora.store",
            DisplayName: "Aurora Store",
            Category: "Store",
            RequiresArmTranslation: false,
            Versions:
            [
                new("4.6.4", 65, "universal", "https://auroraoss.com/downloads/AuroraStore/Release/AuroraStore_4.6.4.apk", null, "2024-12-08", 8.2),
                new("4.6.3", 64, "universal", "https://auroraoss.com/downloads/AuroraStore/Release/AuroraStore_4.6.3.apk", null, "2024-11-15", 8.1),
                new("4.6.1", 62, "universal", "https://auroraoss.com/downloads/AuroraStore/Release/AuroraStore_4.6.1.apk", null, "2024-10-12", 8.0),
            ]),
        new(
            AppId: "facebook",
            PackageId: "com.facebook.katana",
            DisplayName: "Facebook",
            Category: "Social",
            RequiresArmTranslation: true,
            Versions:
            [
                new("493.0.0.48.108", 493004810, "arm64-v8a", "https://mirror.managerprofile.local/apks/com.facebook.katana/493.0.0.48.108/app.apk", null, "2024-12-18", 128.4),
                new("492.0.0.57.109", 492005710, "arm64-v8a", "https://mirror.managerprofile.local/apks/com.facebook.katana/492.0.0.57.109/app.apk", null, "2024-12-05", 126.9),
                new("491.0.0.58.111", 491005811, "arm64-v8a", "https://mirror.managerprofile.local/apks/com.facebook.katana/491.0.0.58.111/app.apk", null, "2024-11-22", 125.7),
            ]),
        new(
            AppId: "tiktok",
            PackageId: "com.zhiliaoapp.musically",
            DisplayName: "TikTok",
            Category: "Social",
            RequiresArmTranslation: true,
            Versions:
            [
                new("37.8.4", 2023708040, "arm64-v8a", "https://mirror.managerprofile.local/apks/com.zhiliaoapp.musically/37.8.4/app.apk", null, "2024-12-19", 184.0),
                new("37.7.3", 2023707030, "arm64-v8a", "https://mirror.managerprofile.local/apks/com.zhiliaoapp.musically/37.7.3/app.apk", null, "2024-12-04", 182.6),
                new("37.6.2", 2023706020, "arm64-v8a", "https://mirror.managerprofile.local/apks/com.zhiliaoapp.musically/37.6.2/app.apk", null, "2024-11-19", 180.9),
            ]),
        new(
            AppId: "instagram",
            PackageId: "com.instagram.android",
            DisplayName: "Instagram",
            Category: "Social",
            RequiresArmTranslation: true,
            Versions:
            [
                new("361.0.0.46.88", 361004688, "arm64-v8a", "https://mirror.managerprofile.local/apks/com.instagram.android/361.0.0.46.88/app.apk", null, "2024-12-17", 94.3),
                new("360.0.0.52.92", 360005292, "arm64-v8a", "https://mirror.managerprofile.local/apks/com.instagram.android/360.0.0.52.92/app.apk", null, "2024-12-03", 92.8),
                new("359.0.0.47.89", 359004789, "arm64-v8a", "https://mirror.managerprofile.local/apks/com.instagram.android/359.0.0.47.89/app.apk", null, "2024-11-20", 91.5),
            ]),
        new(
            AppId: "telegram",
            PackageId: "org.telegram.messenger",
            DisplayName: "Telegram",
            Category: "Messaging",
            RequiresArmTranslation: false,
            Versions:
            [
                new("11.5.3", 55110, "universal", "https://telegram.org/dl/android/apk", null, "2024-12-15", 64.2),
                new("11.4.2", 54120, "universal", "https://mirror.managerprofile.local/apks/org.telegram.messenger/11.4.2/app.apk", null, "2024-11-29", 63.6),
                new("11.3.4", 53340, "universal", "https://mirror.managerprofile.local/apks/org.telegram.messenger/11.3.4/app.apk", null, "2024-11-10", 62.9),
            ]),
        new(
            AppId: "shopee",
            PackageId: "com.shopee.vn",
            DisplayName: "Shopee",
            Category: "Shopping",
            RequiresArmTranslation: true,
            Versions:
            [
                new("3.39.18", 33918, "arm64-v8a", "https://mirror.managerprofile.local/apks/com.shopee.vn/3.39.18/app.apk", null, "2024-12-16", 118.5),
                new("3.38.22", 33822, "arm64-v8a", "https://mirror.managerprofile.local/apks/com.shopee.vn/3.38.22/app.apk", null, "2024-12-01", 116.8),
                new("3.37.15", 33715, "arm64-v8a", "https://mirror.managerprofile.local/apks/com.shopee.vn/3.37.15/app.apk", null, "2024-11-14", 115.2),
            ]),
        new(
            AppId: "zalo",
            PackageId: "com.zing.zalo",
            DisplayName: "Zalo",
            Category: "Messaging",
            RequiresArmTranslation: true,
            Versions:
            [
                new("24.12.01", 241201, "arm64-v8a", "https://mirror.managerprofile.local/apks/com.zing.zalo/24.12.01/app.apk", null, "2024-12-14", 102.4),
                new("24.11.02", 241102, "arm64-v8a", "https://mirror.managerprofile.local/apks/com.zing.zalo/24.11.02/app.apk", null, "2024-11-26", 101.0),
                new("24.10.03", 241003, "arm64-v8a", "https://mirror.managerprofile.local/apks/com.zing.zalo/24.10.03/app.apk", null, "2024-11-02", 99.6),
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
