using ManagerProfile.Core.Enums;

namespace ManagerProfile.Core.Models;

public sealed class CorePackageDescriptor
{
    public string Name { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string DownloadUrl { get; set; } = string.Empty;
    public string? ExpectedSha256 { get; set; }
    public CoreArchiveFormat? ArchiveFormat { get; set; }
    public string? RelativeExecutablePath { get; set; }
    public BrowserEngineType EngineType { get; set; } = BrowserEngineType.PortableChromium;
    public bool SetAsDefault { get; set; }
    public bool OverwriteExisting { get; set; }
}
