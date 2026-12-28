namespace ManagerProfile.Api;

public sealed class LocalApiOptions
{
    public const string PortSettingKey = "api.port";
    public const string ApiKeySettingKey = "api.key";
    public const string RequireAuthSettingKey = "api.require_auth";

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

    /// <summary>
    /// Optional shared secret required in the <c>X-API-Key</c> header for all <c>/api/v1/*</c> requests.
    /// Mandatory when binding to a non-loopback address and <see cref="RequireApiKeyForNonLoopback"/> is true.
    /// </summary>
    public string? ApiKey { get; init; }

    /// <summary>
    /// Enforces that non-loopback binds cannot start without an <see cref="ApiKey"/>.
    /// </summary>
    public bool RequireApiKeyForNonLoopback { get; init; } = true;

    /// <summary>
    /// When true, <c>POST /api/v1/profiles/{id}/start</c> defaults <c>headless</c> to <c>true</c> (<c>--headless=new</c>)
    /// when the client omits it.
    /// </summary>
    public bool ForceHeadless { get; init; }

    public TimeSpan ShutdownTimeout { get; init; } = TimeSpan.FromSeconds(5);
}
