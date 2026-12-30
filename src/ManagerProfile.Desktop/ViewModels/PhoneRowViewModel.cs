using CommunityToolkit.Mvvm.ComponentModel;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Desktop.ViewModels;

public sealed partial class PhoneRowViewModel : ObservableObject
{
    public PhoneRowViewModel(
        PhoneProfile model,
        string providerName,
        bool supportsScreenStream,
        string groupName,
        string tagsSummary,
        string proxySummary,
        int index,
        ProfileNetworkMode? networkModeOverride = null,
        string? networkBadgeText = null,
        string? networkDetailText = null)
    {
        Model = model;
        Id = model.Id;
        ProviderName = providerName;
        SupportsScreenStream = supportsScreenStream;
        GroupName = groupName;
        TagsSummary = tagsSummary;
        ProxySummary = proxySummary;
        NetworkMode = networkModeOverride ?? model.NetworkMode;
        NetworkBadgeText = !string.IsNullOrWhiteSpace(networkBadgeText)
            ? networkBadgeText
            : NetworkMode switch
            {
                ProfileNetworkMode.Vpn => "VPN",
                ProfileNetworkMode.Proxy => "Proxy",
                _ => "Trực tiếp",
            };
        NetworkDetailText = networkDetailText ?? (NetworkMode == ProfileNetworkMode.Direct ? string.Empty : proxySummary);
        _index = index;
        _status = model.Status;
        _hasPendingBootstrapApps = ComputeHasPendingBootstrapApps(model);
    }

    public PhoneProfile Model { get; }
    public Guid Id { get; }
    public string Name => Model.Name;
    public string ShortId => Id.ToString("N")[..8];
    public PhoneOsType OsType => Model.OsType;
    public bool IsAndroid => OsType == PhoneOsType.Android;
    public bool IsIos => OsType == PhoneOsType.iOS;
    public string OsLabel => OsType == PhoneOsType.iOS ? $"iOS {Model.DeviceSpec.OsVersion}" : $"Android {Model.DeviceSpec.OsVersion}";
    public string OsIconPath => OsType == PhoneOsType.iOS ? AppIconCatalog.OsIos : AppIconCatalog.OsAndroid;
    public string ModelSummary => string.IsNullOrWhiteSpace(Model.DeviceSpec.DeviceName)
        ? Model.DeviceSpec.Model
        : $"{Model.DeviceSpec.Brand} {Model.DeviceSpec.DeviceName}";
    public string ResolutionSummary => $"{Model.DeviceSpec.ScreenWidth}×{Model.DeviceSpec.ScreenHeight} • {Model.DeviceSpec.RamGb}GB RAM";
    public PhoneRamOptimizationMode RamMode => Model.RamMode;
    public string RamModeBadge => Model.RamMode switch
    {
        PhoneRamOptimizationMode.Standard => "Chuẩn",
        PhoneRamOptimizationMode.UltraLowRam => "Tiết kiệm",
        _ => "Cân bằng",
    };
    public string ProviderName { get; }
    public bool SupportsScreenStream { get; }
    public string GroupName { get; }
    public string TagsSummary { get; }
    public string ProxySummary { get; }
    public ProfileNetworkMode NetworkMode { get; }
    public string NetworkBadgeText { get; }
    public string NetworkDetailText { get; }
    public bool HasNetworkDetail => !string.IsNullOrWhiteSpace(NetworkDetailText);
    public bool IsNetworkVpn => NetworkMode == ProfileNetworkMode.Vpn;
    public bool IsNetworkProxy => NetworkMode == ProfileNetworkMode.Proxy;
    public bool IsNetworkDirect => NetworkMode == ProfileNetworkMode.Direct;
    public string NetworkTooltip => HasNetworkDetail ? $"{NetworkBadgeText} • {NetworkDetailText}" : NetworkBadgeText;
    public string DeviceTooltip => $"{Name} • {OsLabel} • {ModelSummary} • {ResolutionSummary} • Nhóm: {GroupName} • Thẻ: {TagsSummary}";

    [ObservableProperty]
    private int _index;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunning))]
    [NotifyPropertyChangedFor(nameof(IsStopped))]
    [NotifyPropertyChangedFor(nameof(IsTransitioning))]
    [NotifyPropertyChangedFor(nameof(CanStart))]
    [NotifyPropertyChangedFor(nameof(CanStop))]
    [NotifyPropertyChangedFor(nameof(CanStartOrStop))]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(PrimaryActionLabel))]
    [NotifyPropertyChangedFor(nameof(PrimaryActionIconPath))]
    private PhoneStatus _status;

    [ObservableProperty]
    private string _telemetrySummary = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTransitioning))]
    [NotifyPropertyChangedFor(nameof(CanStart))]
    [NotifyPropertyChangedFor(nameof(CanStop))]
    [NotifyPropertyChangedFor(nameof(CanStartOrStop))]
    [NotifyPropertyChangedFor(nameof(PrimaryActionLabel))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTransitioning))]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(PrimaryActionLabel))]
    private bool _isStopping;

    [ObservableProperty]
    private bool _hasPendingBootstrapApps;

    public bool IsRunning => Status == PhoneStatus.Running;
    public bool IsStopped => Status == PhoneStatus.Stopped;
    public bool IsTransitioning => IsBusy || IsStopping || Status is PhoneStatus.Booting or PhoneStatus.Rebooting;
    public bool CanStart => !IsBusy && Status is PhoneStatus.Stopped or PhoneStatus.Error;
    public bool CanStop => !IsBusy && Status == PhoneStatus.Running;
    public bool CanStartOrStop => CanStart || CanStop;

    public string StatusText => IsStopping
        ? "Đang dừng..."
        : Status switch
        {
            PhoneStatus.Running => "Đang chạy",
            PhoneStatus.Booting => "Đang khởi động",
            PhoneStatus.Rebooting => "Đang khởi động lại",
            PhoneStatus.Error => "Lỗi",
            _ => "Đã dừng",
        };

    public string PrimaryActionLabel => IsStopping
        ? "Đang dừng..."
        : IsRunning
            ? "Dừng"
            : IsTransitioning
                ? "Đang mở..."
                : "Mở";
    public string PrimaryActionIconPath => IsRunning ? AppIconCatalog.Stop : AppIconCatalog.Play;

    public void ApplyTelemetry(PhoneTelemetry? telemetry)
    {
        if (!IsRunning || telemetry is null)
        {
            TelemetrySummary = string.Empty;
            return;
        }

        TelemetrySummary = $"Pin {telemetry.BatteryPercent}% • RAM {telemetry.RamUsedMb}/{telemetry.RamTotalMb} MB • {telemetry.NetworkType}";
    }

    public void RefreshPendingBootstrapApps(PhoneProfile? refreshedModel = null)
    {
        var target = refreshedModel ?? Model;
        HasPendingBootstrapApps = ComputeHasPendingBootstrapApps(target);
    }

    private static bool ComputeHasPendingBootstrapApps(PhoneProfile profile) =>
        profile.BootstrapApps.Any(app => !profile.InstalledBootstrapApps.Any(rec =>
            string.Equals(rec.PackageId, app.PackageId, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(rec.VersionName, app.VersionName, StringComparison.OrdinalIgnoreCase)));
}
