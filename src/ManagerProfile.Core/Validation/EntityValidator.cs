using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;

namespace ManagerProfile.Core.Validation;

public static class EntityValidator
{
    public const int MinPort = 1;
    public const int MaxPort = 65535;

    public static void ValidateGroup(ProfileGroup group)
    {
        ArgumentNullException.ThrowIfNull(group);
        RequireNonEmpty(group.Name, nameof(group.Name));
    }

    public static void ValidateTag(Tag tag)
    {
        ArgumentNullException.ThrowIfNull(tag);
        RequireNonEmpty(tag.Name, nameof(tag.Name));
    }

    public static void ValidateProxy(ProxyServer proxy)
    {
        ArgumentNullException.ThrowIfNull(proxy);
        if (!Enum.IsDefined(proxy.ProxyType))
        {
            throw new ArgumentOutOfRangeException(nameof(proxy.ProxyType), proxy.ProxyType, "Unsupported proxy type.");
        }

        if (!Enum.IsDefined(proxy.Status))
        {
            throw new ArgumentOutOfRangeException(nameof(proxy.Status), proxy.Status, "Unsupported proxy status.");
        }

        if (proxy.ProxyType == ProxyType.Direct)
        {
            if (proxy.Port < 0 || proxy.Port > MaxPort)
            {
                throw new ArgumentOutOfRangeException(nameof(proxy.Port), proxy.Port, $"Direct proxy port must be between 0 and {MaxPort}.");
            }
        }
        else
        {
            RequireNonEmpty(proxy.Host, nameof(proxy.Host));
            if (proxy.Port < MinPort || proxy.Port > MaxPort)
            {
                throw new ArgumentOutOfRangeException(nameof(proxy.Port), proxy.Port, $"Proxy port must be between {MinPort} and {MaxPort}.");
            }
        }

        if (proxy.LatencyMs is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(proxy.LatencyMs), proxy.LatencyMs, "Latency cannot be negative.");
        }

        if (!string.IsNullOrWhiteSpace(proxy.RotateIpUrl))
        {
            var trimmedUrl = proxy.RotateIpUrl.Trim();
            if (!Uri.TryCreate(trimmedUrl, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
                string.IsNullOrWhiteSpace(uri.Host))
            {
                throw new ArgumentException("RotateIpUrl must be a valid HTTP or HTTPS URL.", nameof(proxy));
            }
        }
    }

    public static void ValidateBrowserCore(BrowserCore core)
    {
        ArgumentNullException.ThrowIfNull(core);
        RequireNonEmpty(core.Name, nameof(core.Name));
        RequireNonEmpty(core.Version, nameof(core.Version));
        RequireNonEmpty(core.ExecutablePath, nameof(core.ExecutablePath));

        if (!Enum.IsDefined(core.EngineType))
        {
            throw new ArgumentOutOfRangeException(nameof(core.EngineType), core.EngineType, "Unsupported browser engine type.");
        }
    }

    public static void ValidateExtension(BrowserExtension extension)
    {
        ArgumentNullException.ThrowIfNull(extension);
        RequireNonEmpty(extension.Name, nameof(extension.Name));
        RequireNonEmpty(extension.Path, nameof(extension.Path));
    }

    public static void ValidateProfile(Profile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        RequireNonEmpty(profile.Name, nameof(profile.Name));
        RequireNonEmpty(profile.UserDataDir, nameof(profile.UserDataDir));

        if (!Enum.IsDefined(profile.BrowserEngine))
        {
            throw new ArgumentOutOfRangeException(nameof(profile.BrowserEngine), profile.BrowserEngine, "Unsupported browser engine type.");
        }

        if (!Enum.IsDefined(profile.NetworkMode))
        {
            throw new ArgumentOutOfRangeException(nameof(profile.NetworkMode), profile.NetworkMode, "Unsupported profile network mode.");
        }

        if (!Enum.IsDefined(profile.Status))
        {
            throw new ArgumentOutOfRangeException(nameof(profile.Status), profile.Status, "Unsupported profile status.");
        }
    }

    public static void ValidateVpnProfile(VpnProfile vpn)
    {
        ArgumentNullException.ThrowIfNull(vpn);
        RequireNonEmpty(vpn.Name, nameof(vpn.Name));
        RequireNonEmpty(vpn.RawConfigOrUri, nameof(vpn.RawConfigOrUri));
        RequireNonEmpty(vpn.ServerAddress, nameof(vpn.ServerAddress));

        if (!Enum.IsDefined(vpn.Protocol))
        {
            throw new ArgumentOutOfRangeException(nameof(vpn.Protocol), vpn.Protocol, "Unsupported VPN protocol type.");
        }

        if (!Enum.IsDefined(vpn.Status))
        {
            throw new ArgumentOutOfRangeException(nameof(vpn.Status), vpn.Status, "Unsupported VPN status.");
        }

        if (vpn.ServerPort < MinPort || vpn.ServerPort > MaxPort)
        {
            throw new ArgumentOutOfRangeException(nameof(vpn.ServerPort), vpn.ServerPort, $"VPN server port must be between {MinPort} and {MaxPort}.");
        }

        if (vpn.LatencyMs is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(vpn.LatencyMs), vpn.LatencyMs, "Latency cannot be negative.");
        }
    }

    public static void ValidateVpnProvider(VpnProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        RequireNonEmpty(provider.Name, nameof(provider.Name));

        if (!Enum.IsDefined(provider.ProviderType))
        {
            throw new ArgumentOutOfRangeException(nameof(provider.ProviderType), provider.ProviderType, "Unsupported VPN provider type.");
        }

        if (provider.SyncedCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(provider.SyncedCount), provider.SyncedCount, "SyncedCount cannot be negative.");
        }

        if (!string.IsNullOrWhiteSpace(provider.SubscriptionUrl))
        {
            var trimmedUrl = provider.SubscriptionUrl.Trim();
            if (!Uri.TryCreate(trimmedUrl, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
                string.IsNullOrWhiteSpace(uri.Host))
            {
                throw new ArgumentException("SubscriptionUrl must be a valid HTTP or HTTPS URL.", nameof(provider));
            }
        }
    }

    public static void ValidatePhoneProvider(PhoneProviderConfig provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        RequireNonEmpty(provider.Name, nameof(provider.Name));

        if (!Enum.IsDefined(provider.ProviderType))
        {
            throw new ArgumentOutOfRangeException(nameof(provider.ProviderType), provider.ProviderType, "Unsupported phone provider type.");
        }

        if (!Enum.IsDefined(provider.SupportedOs))
        {
            throw new ArgumentOutOfRangeException(nameof(provider.SupportedOs), provider.SupportedOs, "Unsupported phone OS support flag.");
        }
    }

    public static void ValidatePhoneProfile(PhoneProfile phone)
    {
        ArgumentNullException.ThrowIfNull(phone);
        RequireNonEmpty(phone.Name, nameof(phone.Name));
        RequireNonEmpty(phone.DataDirectory, nameof(phone.DataDirectory));

        if (phone.ProviderId == Guid.Empty)
        {
            throw new ArgumentException("ProviderId cannot be empty.", nameof(phone));
        }

        if (!Enum.IsDefined(phone.OsType))
        {
            throw new ArgumentOutOfRangeException(nameof(phone.OsType), phone.OsType, "Unsupported phone OS type.");
        }

        if (!Enum.IsDefined(phone.NetworkMode))
        {
            throw new ArgumentOutOfRangeException(nameof(phone.NetworkMode), phone.NetworkMode, "Unsupported phone network mode.");
        }

        if (!Enum.IsDefined(phone.Status))
        {
            throw new ArgumentOutOfRangeException(nameof(phone.Status), phone.Status, "Unsupported phone status.");
        }
    }

    public static void ValidateSettingKey(string key)
    {
        RequireNonEmpty(key, nameof(key));
    }

    private static void RequireNonEmpty(string? value, string paramName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"{paramName} cannot be null, empty, or whitespace.", paramName);
        }
    }
}
