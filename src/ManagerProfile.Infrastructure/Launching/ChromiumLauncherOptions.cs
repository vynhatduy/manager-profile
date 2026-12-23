namespace ManagerProfile.Infrastructure.Launching;

public sealed class ChromiumLauncherOptions
{
    public const string DisableSandboxEnvVar = "MP_DISABLE_CHROMIUM_SANDBOX";
    public const string DisableDevShmUsageEnvVar = "MP_DISABLE_DEV_SHM_USAGE";

    public TimeSpan CdpReadyTimeout { get; init; } = TimeSpan.FromSeconds(15);
    public TimeSpan CdpCommandTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Passes <c>--no-sandbox</c> to Chromium. Keep false on desktop hosts; enable explicitly in
    /// restricted containers (e.g. Docker without user namespaces) via <c>MP_DISABLE_CHROMIUM_SANDBOX=1</c>.
    /// </summary>
    public bool DisableSandbox { get; init; }

    /// <summary>
    /// Passes <c>--disable-dev-shm-usage</c> to Chromium. Enable in containers with small <c>/dev/shm</c>
    /// via <c>MP_DISABLE_DEV_SHM_USAGE=1</c>.
    /// </summary>
    public bool DisableDevShmUsage { get; init; }

    public static ChromiumLauncherOptions FromEnvironment() => new()
    {
        DisableSandbox = ReadBoolEnv(DisableSandboxEnvVar),
        DisableDevShmUsage = ReadBoolEnv(DisableDevShmUsageEnvVar),
    };

    private static bool ReadBoolEnv(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        return string.Equals(value, "1", StringComparison.OrdinalIgnoreCase)
               || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
               || string.Equals(value, "yes", StringComparison.OrdinalIgnoreCase);
    }
}
