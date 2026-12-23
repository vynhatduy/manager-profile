using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Entities;

public sealed class PhoneProviderConfig
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public PhoneProviderType ProviderType { get; set; } = PhoneProviderType.Simulated;
    public PhoneOsSupport SupportedOs { get; set; } = PhoneOsSupport.Both;
    public string? BaseUrl { get; set; }
    public string CredentialsJson { get; set; } = "{}";
    public bool IsBuiltIn { get; set; }
    public bool IsEnabled { get; set; } = true;
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public static class BuiltInPhoneProviders
{
    public const string Stage2NotEnabledMessage =
        "Nhà cung cấp này sẽ được kích hoạt ở Giai đoạn 2 (kết nối thiết bị thực tế).";

    public static readonly Guid SimulatedId = Guid.Parse("11111111-1111-4111-8111-111111111101");
    public static readonly Guid LocalAdbBoxId = Guid.Parse("11111111-1111-4111-8111-111111111102");
    public static readonly Guid LocalIosBoxId = Guid.Parse("11111111-1111-4111-8111-111111111103");
    public static readonly Guid CloudApiId = Guid.Parse("11111111-1111-4111-8111-111111111104");
    public static readonly Guid CustomHttpId = Guid.Parse("11111111-1111-4111-8111-111111111105");
    public static readonly Guid RedroidDockerId = Guid.Parse("11111111-1111-4111-8111-111111111106");

    public static IReadOnlyList<PhoneProviderConfig> CreateDefaults(DateTimeOffset nowUtc) =>
    [
        new PhoneProviderConfig
        {
            Id = SimulatedId,
            Name = "Simulated (Giả lập cục bộ)",
            ProviderType = PhoneProviderType.Simulated,
            SupportedOs = PhoneOsSupport.Both,
            BaseUrl = "sim://127.0.0.1",
            CredentialsJson = "{}",
            IsBuiltIn = true,
            IsEnabled = true,
            CreatedAtUtc = nowUtc,
            UpdatedAtUtc = nowUtc,
        },
        new PhoneProviderConfig
        {
            Id = LocalAdbBoxId,
            Name = "Local ADB Box (Giai đoạn 2)",
            ProviderType = PhoneProviderType.LocalAdbBox,
            SupportedOs = PhoneOsSupport.Android,
            BaseUrl = null,
            CredentialsJson = "{}",
            IsBuiltIn = true,
            IsEnabled = false,
            CreatedAtUtc = nowUtc,
            UpdatedAtUtc = nowUtc,
        },
        new PhoneProviderConfig
        {
            Id = LocalIosBoxId,
            Name = "Local iOS Box (Giai đoạn 2)",
            ProviderType = PhoneProviderType.LocalIosBox,
            SupportedOs = PhoneOsSupport.iOS,
            BaseUrl = null,
            CredentialsJson = "{}",
            IsBuiltIn = true,
            IsEnabled = false,
            CreatedAtUtc = nowUtc,
            UpdatedAtUtc = nowUtc,
        },
        new PhoneProviderConfig
        {
            Id = CloudApiId,
            Name = "Cloud Phone API (Giai đoạn 2)",
            ProviderType = PhoneProviderType.CloudApi,
            SupportedOs = PhoneOsSupport.Both,
            BaseUrl = null,
            CredentialsJson = "{}",
            IsBuiltIn = true,
            IsEnabled = false,
            CreatedAtUtc = nowUtc,
            UpdatedAtUtc = nowUtc,
        },
        new PhoneProviderConfig
        {
            Id = CustomHttpId,
            Name = "Custom HTTP Provider (Giai đoạn 2)",
            ProviderType = PhoneProviderType.CustomHttp,
            SupportedOs = PhoneOsSupport.Both,
            BaseUrl = null,
            CredentialsJson = "{}",
            IsBuiltIn = true,
            IsEnabled = false,
            CreatedAtUtc = nowUtc,
            UpdatedAtUtc = nowUtc,
        },
        new PhoneProviderConfig
        {
            Id = RedroidDockerId,
            Name = "Android Docker (Redroid)",
            ProviderType = PhoneProviderType.RedroidDocker,
            SupportedOs = PhoneOsSupport.Android,
            BaseUrl = "docker://local",
            CredentialsJson = new RedroidProviderSettings().ToJson(),
            IsBuiltIn = true,
            IsEnabled = true,
            CreatedAtUtc = nowUtc,
            UpdatedAtUtc = nowUtc,
        },
    ];
}
