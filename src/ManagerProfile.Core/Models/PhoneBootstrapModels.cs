namespace ManagerProfile.Core.Models;

public sealed record PhoneAppVersionDescriptor(
    string VersionName,
    long VersionCode,
    string Abi,
    string DownloadUrl,
    string? Sha256,
    string ReleaseDate,
    double SizeMb)
{
    public string DisplayLabel => $"{VersionName} ({Abi}, {SizeMb:0.#} MB)";
    public override string ToString() => DisplayLabel;
}

public sealed record PhoneAppCatalogItem(
    string AppId,
    string PackageId,
    string DisplayName,
    string Category,
    bool RequiresArmTranslation,
    IReadOnlyList<PhoneAppVersionDescriptor> Versions);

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
    string PackageId);
