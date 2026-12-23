using CommunityToolkit.Mvvm.ComponentModel;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Desktop.ViewModels;

public sealed partial class PhoneBootstrapAppItemViewModel : ObservableObject
{
    public PhoneBootstrapAppItemViewModel(PhoneAppCatalogItem item)
    {
        Item = item;
        Versions = item.Versions;
        _selectedVersion = item.Versions.FirstOrDefault();
    }

    public PhoneAppCatalogItem Item { get; }
    public string AppId => Item.AppId;
    public string PackageId => Item.PackageId;
    public string DisplayName => Item.DisplayName;
    public string Category => Item.Category;
    public bool RequiresArmTranslation => Item.RequiresArmTranslation;
    public string ArmTooltip => RequiresArmTranslation
        ? "Ứng dụng này cần ARM translation (libndk_translation). Dùng script scripts/build-redroid-arm.sh hoặc chọn file .apk x86_64."
        : "Tương thích trực tiếp / universal APK.";
    public IReadOnlyList<PhoneAppVersionDescriptor> Versions { get; }

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private PhoneAppVersionDescriptor? _selectedVersion;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLocalApk))]
    [NotifyPropertyChangedFor(nameof(LocalApkLabel))]
    private string _localApkPath = string.Empty;

    public bool HasLocalApk => !string.IsNullOrWhiteSpace(LocalApkPath);
    public string LocalApkLabel => HasLocalApk ? Path.GetFileName(LocalApkPath) : "Chọn .apk";

    public PhoneBootstrapAppSelection ToSelection()
    {
        var ver = SelectedVersion ?? Versions[0];
        return new PhoneBootstrapAppSelection(
            AppId: AppId,
            PackageId: PackageId,
            DisplayName: DisplayName,
            VersionName: ver.VersionName,
            VersionCode: ver.VersionCode,
            DownloadUrl: ver.DownloadUrl,
            LocalApkPath: string.IsNullOrWhiteSpace(LocalApkPath) ? null : LocalApkPath.Trim());
    }
}
