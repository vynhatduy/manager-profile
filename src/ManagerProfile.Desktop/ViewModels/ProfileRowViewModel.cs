using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Desktop.ViewModels;

public sealed partial class ProfileRowViewModel : ObservableObject
{
    private readonly Action<ProfileRowViewModel>? _selectionChanged;
    private readonly Func<ProfileRowViewModel, Task>? _toggleAction;
    private readonly Func<ProfileRowViewModel, Task>? _editAction;
    private readonly Func<ProfileRowViewModel, Task>? _cloneAction;
    private readonly Func<ProfileRowViewModel, Task>? _cloudPushAction;
    private readonly Func<ProfileRowViewModel, Task>? _cloudPullAction;
    private readonly Action<ProfileRowViewModel>? _deleteAction;
    private readonly Func<ProfileRowViewModel, Task>? _restoreAction;
    private readonly Action<ProfileRowViewModel>? _permanentDeleteAction;
    private readonly Func<ProfileRowViewModel, Task>? _copyUuidAction;
    private readonly Func<ProfileRowViewModel, Task>? _purgeMemoryAction;
    private readonly Func<ProfileRowViewModel, Task>? _cleanCacheAction;
    private readonly Func<ProfileRowViewModel, Task>? _importCookieAction;
    private readonly Func<ProfileRowViewModel, Task>? _exportCookieAction;
    private readonly Func<ProfileRowViewModel, Task>? _rotateProxyAction;

    public ProfileRowViewModel(
        Guid id,
        string name,
        string? notes,
        BrowserEngineType engineType,
        Guid? groupId,
        string groupName,
        IReadOnlyList<Guid> tagIds,
        IReadOnlyList<string> tagNames,
        string proxyDisplay,
        string proxyCountryCode,
        string userDataDir,
        ProfileStatus status,
        long ramBytes = 0,
        Action<ProfileRowViewModel>? selectionChanged = null,
        Func<ProfileRowViewModel, Task>? toggleAction = null,
        Func<ProfileRowViewModel, Task>? editAction = null,
        Func<ProfileRowViewModel, Task>? cloneAction = null,
        Func<ProfileRowViewModel, Task>? cloudPushAction = null,
        Func<ProfileRowViewModel, Task>? cloudPullAction = null,
        DateTimeOffset? createdAt = null,
        FingerprintOs osType = FingerprintOs.Windows,
        Action<ProfileRowViewModel>? deleteAction = null,
        DateTimeOffset? lastStartedAt = null,
        bool needsResourcePackage = false,
        Func<ProfileRowViewModel, Task>? copyUuidAction = null,
        Func<ProfileRowViewModel, Task>? purgeMemoryAction = null,
        bool hasProxyRotateUrl = false,
        Func<ProfileRowViewModel, Task>? rotateProxyAction = null,
        DateTimeOffset? deletedAtUtc = null,
        Func<ProfileRowViewModel, Task>? restoreAction = null,
        Action<ProfileRowViewModel>? permanentDeleteAction = null,
        Func<ProfileRowViewModel, Task>? cleanCacheAction = null,
        Func<ProfileRowViewModel, Task>? importCookieAction = null,
        Func<ProfileRowViewModel, Task>? exportCookieAction = null,
        ProfileNetworkMode networkMode = ProfileNetworkMode.Direct,
        string? vpnBadgeText = null)
    {
        Id = id;
        Name = name;
        Notes = notes;
        NotesDisplay = string.IsNullOrWhiteSpace(notes) ? "—" : notes.Trim();
        EngineType = engineType;
        var badge = BrowserIconCatalog.GetBadge(engineType);
        EngineDisplayName = badge.DisplayName;
        EngineShortLabel = badge.ShortLabel;
        EngineAccentHex = badge.AccentHex;
        EngineIconPath = badge.PathData;

        GroupId = groupId;
        GroupName = string.IsNullOrWhiteSpace(groupName) ? "Chưa phân nhóm" : groupName;
        TagIds = tagIds;
        TagNames = tagNames;
        TagsSummary = tagNames.Count > 0 ? string.Join(", ", tagNames) : "—";
        ProxyDisplay = string.IsNullOrWhiteSpace(proxyDisplay) ? "Trực tiếp" : proxyDisplay;
        ProxyCountryCode = string.IsNullOrWhiteSpace(proxyCountryCode) ? string.Empty : proxyCountryCode.ToUpperInvariant();
        NetworkMode = networkMode;
        VpnBadgeText = string.IsNullOrWhiteSpace(vpnBadgeText) ? "VPN" : vpnBadgeText.Trim();
        UserDataDir = userDataDir;
        CreatedAt = createdAt ?? DateTimeOffset.UtcNow;
        CreatedAtDisplay = CreatedAt.ToLocalTime().ToString("dd/MM HH:mm");

        OsType = osType;
        OsDisplayName = osType switch
        {
            FingerprintOs.MacOS => "macOS",
            FingerprintOs.Linux => "Linux",
            _ => "Windows",
        };
        OsIconPath = osType switch
        {
            FingerprintOs.MacOS => AppIconCatalog.OsMacOs,
            FingerprintOs.Linux => AppIconCatalog.OsLinux,
            _ => AppIconCatalog.OsWindows,
        };

        LastStartedAt = lastStartedAt;
        _needsResourcePackage = needsResourcePackage;
        _status = status;
        _ramBytes = ramBytes;
        _selectionChanged = selectionChanged;
        _toggleAction = toggleAction;
        _editAction = editAction;
        _cloneAction = cloneAction;
        _cloudPushAction = cloudPushAction;
        _cloudPullAction = cloudPullAction;
        _deleteAction = deleteAction;
        _restoreAction = restoreAction;
        _permanentDeleteAction = permanentDeleteAction;
        _copyUuidAction = copyUuidAction;
        _purgeMemoryAction = purgeMemoryAction;
        _cleanCacheAction = cleanCacheAction;
        _importCookieAction = importCookieAction;
        _exportCookieAction = exportCookieAction;
        HasProxyRotateUrl = hasProxyRotateUrl;
        _rotateProxyAction = rotateProxyAction;
        DeletedAtUtc = deletedAtUtc;

        ToggleCommand = new AsyncRelayCommand(ExecuteToggleAsync, () => !IsBusy && !IsTrashed);
        EditCommand = new AsyncRelayCommand(ExecuteEditAsync, () => !IsBusy && !IsTrashed);
        CloneCommand = new AsyncRelayCommand(ExecuteCloneAsync, () => !IsBusy && !IsTrashed);
        CloudPushCommand = new AsyncRelayCommand(ExecuteCloudPushAsync, () => !IsBusy && !IsCloudBusy && !IsTrashed);
        CloudPullCommand = new AsyncRelayCommand(ExecuteCloudPullAsync, () => !IsBusy && !IsCloudBusy && !IsTrashed);
        DeleteCommand = new RelayCommand(ExecuteDelete, () => !IsBusy && !IsTrashed);
        RestoreCommand = new AsyncRelayCommand(ExecuteRestoreAsync, () => !IsBusy && IsTrashed);
        PermanentDeleteCommand = new RelayCommand(ExecutePermanentDelete, () => !IsBusy && IsTrashed);
        CopyUuidCommand = new AsyncRelayCommand(ExecuteCopyUuidAsync);
        PurgeMemoryCommand = new AsyncRelayCommand(ExecutePurgeMemoryAsync, () => IsRunning && !IsBusy);
        CleanCacheCommand = new AsyncRelayCommand(ExecuteCleanCacheAsync, () => !IsRunning && !IsBusy && !IsTrashed);
        ImportCookieCommand = new AsyncRelayCommand(ExecuteImportCookieAsync, () => !IsRunning && !IsBusy && !IsTrashed);
        ExportCookieCommand = new AsyncRelayCommand(ExecuteExportCookieAsync, () => !IsRunning && !IsBusy && !IsTrashed);
        RotateProxyCommand = new AsyncRelayCommand(ExecuteRotateProxyAsync, () => HasProxyRotateUrl && !IsBusy && !IsTrashed);
    }

    public Guid Id { get; }
    public string Name { get; }
    public string? Notes { get; }
    public string NotesDisplay { get; }
    public string ShortId => Id.ToString("N")[..8];

    public string UuidText => Id.ToString("D");

    public string UuidShortDisplay => $"{UuidText[..8]}…{UuidText[^4..]}";
    public BrowserEngineType EngineType { get; }
    public string EngineDisplayName { get; }
    public string EngineShortLabel { get; }
    public string EngineAccentHex { get; }
    public string EngineIconPath { get; }
    public Guid? GroupId { get; }
    public string GroupName { get; }
    public IReadOnlyList<Guid> TagIds { get; }
    public IReadOnlyList<string> TagNames { get; }
    public string TagsSummary { get; }
    public string GroupTagsSummary => TagNames.Count > 0 ? $"{GroupName} • {TagsSummary}" : GroupName;
    public string ProfileMetaTooltip => $"{Name} • {EngineDisplayName} ({UuidText})\nNhóm: {GroupName} • Thẻ: {TagsSummary}";
    public string NetworkTooltip => IsNetworkVpn
        ? $"{VpnBadgeText} • {ProxyDisplay}"
        : IsNetworkProxy
            ? (HasCountryCode ? $"Proxy [{ProxyCountryCode}] • {ProxyDisplay}" : $"Proxy • {ProxyDisplay}")
            : "Trực tiếp";
    public string ProxyDisplay { get; }
    public string ProxyCountryCode { get; }
    public bool HasCountryCode => !string.IsNullOrEmpty(ProxyCountryCode);
    public ProfileNetworkMode NetworkMode { get; }
    public string VpnBadgeText { get; }
    public bool IsNetworkVpn => NetworkMode == ProfileNetworkMode.Vpn;
    public bool IsNetworkProxy => NetworkMode == ProfileNetworkMode.Proxy;
    public bool IsNetworkDirect => NetworkMode == ProfileNetworkMode.Direct;
    public string UserDataDir { get; }
    public DateTimeOffset CreatedAt { get; }
    public string CreatedAtDisplay { get; }
    public FingerprintOs OsType { get; }
    public string OsDisplayName { get; }
    public string OsIconPath { get; }
    public DateTimeOffset? LastStartedAt { get; }
    public DateTimeOffset? DeletedAtUtc { get; }
    public bool IsTrashed => DeletedAtUtc.HasValue;
    public bool IsActiveProfile => !IsTrashed;

    public string DeletedAtDisplay => DeletedAtUtc is { } deleted
        ? $"Xóa {deleted.ToLocalTime():dd/MM HH:mm}"
        : string.Empty;

    public string DateSubtitleDisplay => IsTrashed ? DeletedAtDisplay : LastRunShortDisplay;

    public string LastRunDisplay => LastStartedAt is { } last
        ? $"Lần chạy cuối: {last.ToLocalTime():dd/MM HH:mm}"
        : "Chưa mở lần nào";

    /// <summary>Compact last-run label that fits the dashboard date column without clipping.</summary>
    public string LastRunShortDisplay => LastStartedAt is { } last
        ? $"Cuối {last.ToLocalTime():dd/MM HH:mm}"
        : "Chưa mở lần nào";

    public IAsyncRelayCommand ToggleCommand { get; }
    public IAsyncRelayCommand EditCommand { get; }
    public IAsyncRelayCommand CloneCommand { get; }
    public IAsyncRelayCommand CloudPushCommand { get; }
    public IAsyncRelayCommand CloudPullCommand { get; }
    public IRelayCommand DeleteCommand { get; }
    public IAsyncRelayCommand RestoreCommand { get; }
    public IRelayCommand PermanentDeleteCommand { get; }
    public IAsyncRelayCommand CopyUuidCommand { get; }
    public IAsyncRelayCommand PurgeMemoryCommand { get; }
    public IAsyncRelayCommand CleanCacheCommand { get; }
    public IAsyncRelayCommand ImportCookieCommand { get; }
    public IAsyncRelayCommand ExportCookieCommand { get; }
    public bool HasProxyRotateUrl { get; }
    public IAsyncRelayCommand RotateProxyCommand { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResourcePackageHint))]
    private bool _needsResourcePackage;

    public string ResourcePackageHint => NeedsResourcePackage
        ? $"Chưa tải gói {EngineDisplayName} · mở lần đầu sẽ tải"
        : string.Empty;

    [ObservableProperty]
    private int _sequenceNumber;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CloudSyncLabel))]
    [NotifyPropertyChangedFor(nameof(IsCloudSynced))]
    [NotifyPropertyChangedFor(nameof(IsCloudLockedByOther))]
    [NotifyPropertyChangedFor(nameof(IsCloudError))]
    private ProfileCloudSyncState _cloudSyncState = ProfileCloudSyncState.NotConfigured;

    [ObservableProperty]
    private string _cloudSyncTooltip = "Chưa kiểm tra Cloud Sync";

    [ObservableProperty]
    private bool _isCloudBusy;

    public bool IsCloudSynced => CloudSyncState == ProfileCloudSyncState.Synced;
    public bool IsCloudLockedByOther => CloudSyncState == ProfileCloudSyncState.LockedByOther;
    public bool IsCloudError => CloudSyncState is ProfileCloudSyncState.Error or ProfileCloudSyncState.LockExpired;

    public string CloudSyncLabel => CloudSyncState switch
    {
        ProfileCloudSyncState.Synced => "Đã đồng bộ",
        ProfileCloudSyncState.LockedByMe => "Khóa (máy này)",
        ProfileCloudSyncState.LockedByOther => "Đang bị khóa",
        ProfileCloudSyncState.LockExpired => "Khóa hết hạn",
        ProfileCloudSyncState.Syncing => "Đang đồng bộ...",
        ProfileCloudSyncState.Error => "Lỗi",
        ProfileCloudSyncState.NotSynced => "Cục bộ",
        _ => "—",
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunning))]
    [NotifyPropertyChangedFor(nameof(IsActionLoading))]
    [NotifyPropertyChangedFor(nameof(CanStart))]
    [NotifyPropertyChangedFor(nameof(CanStop))]
    [NotifyPropertyChangedFor(nameof(StatusLabel))]
    [NotifyPropertyChangedFor(nameof(StatusDisplayText))]
    [NotifyPropertyChangedFor(nameof(RamDisplay))]
    [NotifyPropertyChangedFor(nameof(ActionButtonText))]
    [NotifyPropertyChangedFor(nameof(ActionButtonDisplayText))]
    [NotifyPropertyChangedFor(nameof(ActionIconPath))]
    private ProfileStatus _status;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RamDisplay))]
    private long _ramBytes;

    [ObservableProperty]
    private bool _isOverMemoryLimit;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart))]
    [NotifyPropertyChangedFor(nameof(CanStop))]
    private bool _isBusy;

    public bool IsRunning => Status == ProfileStatus.Running;
    public bool IsActionLoading => Status is ProfileStatus.Starting or ProfileStatus.Stopping;
    public bool CanStart => !IsBusy && Status is ProfileStatus.Stopped or ProfileStatus.Error;
    public bool CanStop => !IsBusy && Status == ProfileStatus.Running;

    // Preserved for legacy ViewModel test compatibility.
    public string StatusLabel => Status switch
    {
        ProfileStatus.Running => "Running",
        ProfileStatus.Starting => "Starting...",
        ProfileStatus.Stopping => "Stopping...",
        ProfileStatus.Error => "Error",
        _ => "Stopped",
    };

    public string StatusDisplayText => Status switch
    {
        ProfileStatus.Running => "Đang mở",
        ProfileStatus.Starting => "Đang mở...",
        ProfileStatus.Stopping => "Đang dừng...",
        ProfileStatus.Error => "Lỗi",
        _ => "Đã dừng",
    };

    public string RamDisplay =>
        Status == ProfileStatus.Running
            ? $"{Math.Max(0L, RamBytes) / (1024d * 1024d):0.0} MB"
            : "—";

    // Preserved for legacy ViewModel test compatibility.
    public string ActionButtonText => IsRunning ? "Stop" : "Start";

    /// <summary>Play triangle when stopped, stop square when running (filled glyphs).</summary>
    public string ActionIconPath => IsRunning ? AppIconCatalog.Stop : AppIconCatalog.Play;

    public string ActionButtonDisplayText => Status switch
    {
        ProfileStatus.Running => "Dừng",
        ProfileStatus.Starting => "Đang mở...",
        ProfileStatus.Stopping => "Đang dừng...",
        _ => "Mở",
    };

    partial void OnIsSelectedChanged(bool value) => _selectionChanged?.Invoke(this);

    partial void OnStatusChanged(ProfileStatus value)
    {
        PurgeMemoryCommand.NotifyCanExecuteChanged();
        CleanCacheCommand.NotifyCanExecuteChanged();
        ImportCookieCommand.NotifyCanExecuteChanged();
        ExportCookieCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsBusyChanged(bool value)
    {
        ToggleCommand.NotifyCanExecuteChanged();
        EditCommand.NotifyCanExecuteChanged();
        CloneCommand.NotifyCanExecuteChanged();
        CloudPushCommand.NotifyCanExecuteChanged();
        CloudPullCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
        RestoreCommand.NotifyCanExecuteChanged();
        PermanentDeleteCommand.NotifyCanExecuteChanged();
        PurgeMemoryCommand.NotifyCanExecuteChanged();
        CleanCacheCommand.NotifyCanExecuteChanged();
        ImportCookieCommand.NotifyCanExecuteChanged();
        ExportCookieCommand.NotifyCanExecuteChanged();
        RotateProxyCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsCloudBusyChanged(bool value)
    {
        CloudPushCommand.NotifyCanExecuteChanged();
        CloudPullCommand.NotifyCanExecuteChanged();
    }

    private Task ExecuteToggleAsync() =>
        _toggleAction is not null ? _toggleAction(this) : Task.CompletedTask;

    private Task ExecuteEditAsync() =>
        _editAction is not null ? _editAction(this) : Task.CompletedTask;

    private Task ExecuteCloneAsync() =>
        _cloneAction is not null ? _cloneAction(this) : Task.CompletedTask;

    private Task ExecuteCloudPushAsync() =>
        _cloudPushAction is not null ? _cloudPushAction(this) : Task.CompletedTask;

    private Task ExecuteCloudPullAsync() =>
        _cloudPullAction is not null ? _cloudPullAction(this) : Task.CompletedTask;

    private void ExecuteDelete() => _deleteAction?.Invoke(this);

    private Task ExecuteRestoreAsync() =>
        _restoreAction is not null ? _restoreAction(this) : Task.CompletedTask;

    private void ExecutePermanentDelete() => _permanentDeleteAction?.Invoke(this);

    private Task ExecuteCopyUuidAsync() =>
        _copyUuidAction is not null ? _copyUuidAction(this) : Task.CompletedTask;

    private Task ExecutePurgeMemoryAsync() =>
        _purgeMemoryAction is not null ? _purgeMemoryAction(this) : Task.CompletedTask;

    private Task ExecuteCleanCacheAsync() =>
        _cleanCacheAction is not null ? _cleanCacheAction(this) : Task.CompletedTask;

    private Task ExecuteImportCookieAsync() =>
        _importCookieAction is not null ? _importCookieAction(this) : Task.CompletedTask;

    private Task ExecuteExportCookieAsync() =>
        _exportCookieAction is not null ? _exportCookieAction(this) : Task.CompletedTask;

    private Task ExecuteRotateProxyAsync() =>
        _rotateProxyAction is not null ? _rotateProxyAction(this) : Task.CompletedTask;
}
