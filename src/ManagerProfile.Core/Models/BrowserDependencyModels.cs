using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;

namespace ManagerProfile.Core.Models;

public enum BrowserDependencyStage
{
    Checking = 0,
    Downloading = 1,
    VerifyingChecksum = 2,
    Extracting = 3,
    Registering = 4,
    Completed = 5,
    RequiresManualInstall = 6,
    Cancelled = 7,
    Failed = 8,
    Launching = 9,
    Installing = 10,
}

public enum BrowserDependencyPackageKind
{
    PortableArchive = 0,
    Installer = 1,
}

public sealed record BrowserDependencyEntry(
    BrowserEngineType EngineType,
    string RuntimeId,
    string DisplayName,
    string Version,
    string DownloadUrl,
    string? ExpectedSha256 = null,
    CoreArchiveFormat? ArchiveFormat = null,
    BrowserDependencyPackageKind PackageKind = BrowserDependencyPackageKind.PortableArchive,
    string? RelativeExecutablePath = null);

public sealed record BrowserDependencyProgress(
    BrowserEngineType EngineType,
    BrowserDependencyStage Stage,
    long BytesReceived,
    long? TotalBytes,
    double? Percent,
    string Message);

public sealed record BrowserDependencyStatus(
    bool IsReady,
    BrowserEngineType EngineType,
    BrowserCore? Core,
    bool RequiresDownload,
    string Message);

public sealed record BrowserDependencyResult(
    bool Success,
    BrowserDependencyStatus Status,
    BrowserCore? Core = null,
    string? DownloadedFilePath = null,
    bool RequiresManualInstall = false,
    bool WasCancelled = false,
    string Message = "");
