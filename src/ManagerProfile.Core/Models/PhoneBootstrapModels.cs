namespace ManagerProfile.Core.Models;

public sealed record PhoneAppVersionDescriptor(
    string VersionName,
    long VersionCode,
    string Abi,
    string DownloadUrl,
    string? Sha256,
    string ReleaseDate,
    double SizeMb,
    bool SupportsDirectDownload = true)
{
    public bool HasDirectUrl =>
        SupportsDirectDownload &&
        !string.IsNullOrWhiteSpace(DownloadUrl);

    public string DisplayLabel => HasDirectUrl
        ? $"{VersionName} ({Abi}, {SizeMb:0.#} MB)"
        : $"{VersionName} ({Abi}, {SizeMb:0.#} MB — cục bộ)";

    public override string ToString() => DisplayLabel;
}

public sealed record PhoneAppCatalogItem(
    string AppId,
    string PackageId,
    string DisplayName,
    string Category,
    bool RequiresArmTranslation,
    IReadOnlyList<PhoneAppVersionDescriptor> Versions,
    bool SupportsDirectDownload = false,
    string? SourceNote = null);

public sealed record PhoneBootstrapAppSelection(
    string AppId,
    string PackageId,
    string DisplayName,
    string VersionName,
    long VersionCode,
    string DownloadUrl,
    string? LocalApkPath = null);

public sealed record PhoneBootstrapInstallRecord(
    string PackageId,
    string VersionName,
    DateTimeOffset InstalledAtUtc);

public sealed record PhoneBootstrapProgressEventArgs(
    Guid PhoneId,
    string Message,
    int CurrentIndex,
    int TotalCount,
    string PackageId,
    bool IsError = false,
    bool IsCompleted = false,
    int SucceededCount = 0,
    int FailedCount = 0);

public sealed record PhoneBootstrapInstallItemResult(
    string AppId,
    string PackageId,
    string DisplayName,
    string VersionName,
    bool Succeeded,
    string? ErrorMessage = null);

public sealed record PhoneBootstrapInstallSummary(
    Guid PhoneId,
    int TotalCount,
    int SucceededCount,
    int FailedCount,
    IReadOnlyList<PhoneBootstrapInstallItemResult> Items)
{
    public bool HasFailures => FailedCount > 0;

    public string FormatSummaryMessage()
    {
        if (TotalCount == 0)
        {
            return "Không có ứng dụng nào cần cài đặt thêm.";
        }

        if (FailedCount == 0)
        {
            return $"Đã cài xong {SucceededCount}/{TotalCount} ứng dụng.";
        }

        var errorDetails = Items
            .Where(i => !i.Succeeded)
            .Select(i => string.IsNullOrWhiteSpace(i.ErrorMessage)
                ? i.DisplayName
                : $"{i.DisplayName} ({i.ErrorMessage})")
            .ToArray();

        return $"Đã cài xong {SucceededCount}/{TotalCount} ứng dụng. Lỗi: {string.Join("; ", errorDetails)}";
    }
}
