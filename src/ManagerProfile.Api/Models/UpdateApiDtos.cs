using ManagerProfile.Core.Models;

namespace ManagerProfile.Api.Models;

public sealed record UpdateCheckResponse(
    string CurrentVersion,
    string LatestVersion,
    string TagName,
    string ReleaseName,
    string ReleaseNotes,
    string ReleasePageUrl,
    DateTimeOffset? PublishedAtUtc,
    string? AssetName,
    long AssetSizeBytes,
    string? ExpectedSha256,
    AppUpdatePackageKind? PackageKind,
    bool IsUpdateAvailable,
    bool IsSkipped,
    DateTimeOffset CheckedAtUtc);

public sealed record UpdateDownloadResponse(
    string Version,
    string? AssetName,
    string DownloadedFilePath,
    string? VerifiedSha256,
    long AssetSizeBytes,
    AppUpdatePackageKind? PackageKind);
