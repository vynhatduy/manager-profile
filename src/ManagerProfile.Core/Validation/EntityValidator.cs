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

        if (!Enum.IsDefined(profile.Status))
        {
            throw new ArgumentOutOfRangeException(nameof(profile.Status), profile.Status, "Unsupported profile status.");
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
