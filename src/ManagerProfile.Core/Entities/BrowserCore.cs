using ManagerProfile.Core.Enums;

namespace ManagerProfile.Core.Entities;

public sealed class BrowserCore
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public BrowserEngineType EngineType { get; set; } = BrowserEngineType.PortableChromium;
    public string Version { get; set; } = string.Empty;
    public string ExecutablePath { get; set; } = string.Empty;
    public string? InstallDirectory { get; set; }
    public string? ChecksumSha256 { get; set; }
    public bool IsSystemBrowser { get; set; }
    public bool IsDefault { get; set; }
    public bool IsInstalled { get; set; } = true;
    public DateTimeOffset InstalledAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
