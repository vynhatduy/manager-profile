using CommunityToolkit.Mvvm.ComponentModel;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Desktop.ViewModels;

public sealed partial class PhoneBootstrapAppItemViewModel : ObservableObject
{
    public PhoneBootstrapAppItemViewModel(PhoneAppCatalogItem item, string? sharedStoreFilePath = null)
    {
        Item = item;
        Versions = item.Versions;
        _selectedVersion = item.Versions.FirstOrDefault();
        _sharedStoreFilePath = sharedStoreFilePath ?? string.Empty;
    }

    public PhoneAppCatalogItem Item { get; }
    public string AppId => Item.AppId;
    public string PackageId => Item.PackageId;
    public string DisplayName => Item.DisplayName;
    public string Category => Item.Category;
    public bool RequiresArmTranslation => Item.RequiresArmTranslation;
    public bool SupportsDirectDownload => SelectedVersion?.HasDirectUrl ?? Item.SupportsDirectDownload;
    public string ArmTooltip => RequiresArmTranslation
        ? "Ứng dụng này cần ARM translation (libndk_translation). Dùng script scripts/build-redroid-arm.sh hoặc chọn file .apk x86_64."
        : "Tương thích trực tiếp / universal APK.";
    public IReadOnlyList<PhoneAppVersionDescriptor> Versions { get; }

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SupportsDirectDownload))]
    [NotifyPropertyChangedFor(nameof(IsDirectDownloadAvailable))]
    [NotifyPropertyChangedFor(nameof(NeedsLocalApk))]
    [NotifyPropertyChangedFor(nameof(AvailabilityBadgeText))]
    [NotifyPropertyChangedFor(nameof(AvailabilityTooltip))]
    private PhoneAppVersionDescriptor? _selectedVersion;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLocalApk))]
    [NotifyPropertyChangedFor(nameof(HasLocalOrSharedPackage))]
    [NotifyPropertyChangedFor(nameof(IsDirectDownloadAvailable))]
    [NotifyPropertyChangedFor(nameof(NeedsLocalApk))]
    [NotifyPropertyChangedFor(nameof(LocalApkLabel))]
    [NotifyPropertyChangedFor(nameof(AvailabilityBadgeText))]
    [NotifyPropertyChangedFor(nameof(AvailabilityTooltip))]
    private string _localApkPath = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FoundInSharedStore))]
    [NotifyPropertyChangedFor(nameof(HasLocalOrSharedPackage))]
    [NotifyPropertyChangedFor(nameof(IsDirectDownloadAvailable))]
    [NotifyPropertyChangedFor(nameof(NeedsLocalApk))]
    [NotifyPropertyChangedFor(nameof(AvailabilityBadgeText))]
    [NotifyPropertyChangedFor(nameof(AvailabilityTooltip))]
    private string _sharedStoreFilePath = string.Empty;

    public bool HasLocalApk => !string.IsNullOrWhiteSpace(LocalApkPath);
    public bool FoundInSharedStore => !string.IsNullOrWhiteSpace(SharedStoreFilePath);
    public bool HasLocalOrSharedPackage => HasLocalApk || FoundInSharedStore;
    public bool IsDirectDownloadAvailable => !HasLocalOrSharedPackage && (SelectedVersion?.HasDirectUrl ?? false);
    public bool NeedsLocalApk => !HasLocalOrSharedPackage && !(SelectedVersion?.HasDirectUrl ?? false);
    public string LocalApkLabel => HasLocalApk ? Path.GetFileName(LocalApkPath) : "Chọn .apk";

    public string AvailabilityBadgeText => HasLocalApk
        ? "Đã chọn file"
        : FoundInSharedStore
            ? "Có sẵn trong kho"
            : (SelectedVersion?.HasDirectUrl ?? false)
                ? "Tải trực tiếp"
                : "Cần .apk cục bộ";

    public string AvailabilityTooltip => HasLocalApk
        ? $"Dùng file cục bộ: {LocalApkPath}"
        : FoundInSharedStore
            ? $"Tự động dùng file trong kho chung: {SharedStoreFilePath}"
            : !string.IsNullOrWhiteSpace(Item.SourceNote)
                ? Item.SourceNote
                : (SelectedVersion?.HasDirectUrl ?? false)
                    ? "Hỗ trợ tải trực tiếp khi khởi động máy."
                    : "Không có direct link cố định. Hãy chọn file .apk/.xapk cục bộ hoặc chép vào thư mục Kho APK chung.";

    public PhoneBootstrapAppSelection ToSelection()
    {
        var ver = SelectedVersion ?? Versions[0];
        return new PhoneBootstrapAppSelection(
            AppId: AppId,
            PackageId: PackageId,
            DisplayName: DisplayName,
            VersionName: ver.VersionName,
            VersionCode: ver.VersionCode,
            DownloadUrl: ver.HasDirectUrl ? ver.DownloadUrl : string.Empty,
            LocalApkPath: string.IsNullOrWhiteSpace(LocalApkPath) ? null : LocalApkPath.Trim());
    }
}
