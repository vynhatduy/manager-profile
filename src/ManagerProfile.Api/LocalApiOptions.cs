namespace ManagerProfile.Api;

public sealed class LocalApiOptions
{
    public const string PortSettingKey = "api.port";

    public string Host { get; init; } = LocalApiDefaults.DefaultHost;

    /// <summary>
    /// Port to bind. When null, reads <c>api.port</c> from AppSettings or falls back to <see cref="LocalApiDefaults.DefaultPort"/>.
    /// Set to <c>0</c> to let the OS assign an ephemeral loopback port (useful for automated tests).
    /// </summary>
    public int? Port { get; init; }

    /// <summary>
    /// Keep false for local desktop use. Only enable explicitly for remote headless node scenarios.
    /// </summary>
    public bool AllowNonLoopbackHost { get; init; }

    public TimeSpan ShutdownTimeout { get; init; } = TimeSpan.FromSeconds(5);
}
