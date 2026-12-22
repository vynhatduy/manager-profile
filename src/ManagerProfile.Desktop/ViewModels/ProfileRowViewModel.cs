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
        Func<ProfileRowViewModel, Task>? cloudPullAction = null)
    {
        Id = id;
        Name = name;
        Notes = notes;
        EngineType = engineType;
        var badge = BrowserIconCatalog.GetBadge(engineType);
        EngineDisplayName = badge.DisplayName;
        EngineShortLabel = badge.ShortLabel;
        EngineAccentHex = badge.AccentHex;
        EngineIconPath = badge.PathData;

        GroupId = groupId;
        GroupName = string.IsNullOrWhiteSpace(groupName) ? "—" : groupName;
        TagIds = tagIds;
        TagNames = tagNames;
        TagsSummary = tagNames.Count > 0 ? string.Join(", ", tagNames) : "—";
        ProxyDisplay = string.IsNullOrWhiteSpace(proxyDisplay) ? "Direct" : proxyDisplay;
        ProxyCountryCode = string.IsNullOrWhiteSpace(proxyCountryCode) ? string.Empty : proxyCountryCode.ToUpperInvariant();
        UserDataDir = userDataDir;

        _status = status;
        _ramBytes = ramBytes;
        _selectionChanged = selectionChanged;
        _toggleAction = toggleAction;
        _editAction = editAction;
        _cloneAction = cloneAction;
        _cloudPushAction = cloudPushAction;
        _cloudPullAction = cloudPullAction;

        ToggleCommand = new AsyncRelayCommand(ExecuteToggleAsync, () => !IsBusy);
        EditCommand = new AsyncRelayCommand(ExecuteEditAsync, () => !IsBusy);
        CloneCommand = new AsyncRelayCommand(ExecuteCloneAsync, () => !IsBusy);
        CloudPushCommand = new AsyncRelayCommand(ExecuteCloudPushAsync, () => !IsBusy && !IsCloudBusy);
        CloudPullCommand = new AsyncRelayCommand(ExecuteCloudPullAsync, () => !IsBusy && !IsCloudBusy);
    }

    public Guid Id { get; }
    public string Name { get; }
    public string? Notes { get; }
    public string ShortId => Id.ToString("N")[..8];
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
    public string ProxyDisplay { get; }
    public string ProxyCountryCode { get; }
    public bool HasCountryCode => !string.IsNullOrEmpty(ProxyCountryCode);
    public string UserDataDir { get; }

    public IAsyncRelayCommand ToggleCommand { get; }
    public IAsyncRelayCommand EditCommand { get; }
    public IAsyncRelayCommand CloneCommand { get; }
    public IAsyncRelayCommand CloudPushCommand { get; }
    public IAsyncRelayCommand CloudPullCommand { get; }

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CloudSyncLabel))]
    [NotifyPropertyChangedFor(nameof(IsCloudSynced))]
    [NotifyPropertyChangedFor(nameof(IsCloudLockedByOther))]
    [NotifyPropertyChangedFor(nameof(IsCloudError))]
    private ProfileCloudSyncState _cloudSyncState = ProfileCloudSyncState.NotConfigured;

    [ObservableProperty]
    private string _cloudSyncTooltip = "Cloud Sync not checked";

    [ObservableProperty]
    private bool _isCloudBusy;

    public bool IsCloudSynced => CloudSyncState == ProfileCloudSyncState.Synced;
    public bool IsCloudLockedByOther => CloudSyncState == ProfileCloudSyncState.LockedByOther;
    public bool IsCloudError => CloudSyncState is ProfileCloudSyncState.Error or ProfileCloudSyncState.LockExpired;

    public string CloudSyncLabel => CloudSyncState switch
    {
        ProfileCloudSyncState.Synced => "Synced",
        ProfileCloudSyncState.LockedByMe => "Lock (Me)",
        ProfileCloudSyncState.LockedByOther => "Locked",
        ProfileCloudSyncState.LockExpired => "Expired",
        ProfileCloudSyncState.Syncing => "Syncing...",
        ProfileCloudSyncState.Error => "Error",
        ProfileCloudSyncState.NotSynced => "Local",
        _ => "—",
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunning))]
    [NotifyPropertyChangedFor(nameof(CanStart))]
    [NotifyPropertyChangedFor(nameof(CanStop))]
    [NotifyPropertyChangedFor(nameof(StatusLabel))]
    [NotifyPropertyChangedFor(nameof(RamDisplay))]
    [NotifyPropertyChangedFor(nameof(ActionButtonText))]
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
    public bool CanStart => !IsBusy && Status is ProfileStatus.Stopped or ProfileStatus.Error;
    public bool CanStop => !IsBusy && Status == ProfileStatus.Running;

    public string StatusLabel => Status switch
    {
        ProfileStatus.Running => "Running",
        ProfileStatus.Starting => "Starting...",
        ProfileStatus.Stopping => "Stopping...",
        ProfileStatus.Error => "Error",
        _ => "Stopped",
    };

    public string RamDisplay =>
        Status == ProfileStatus.Running
            ? $"{Math.Max(0L, RamBytes) / (1024d * 1024d):0.0} MB"
            : "—";

    public string ActionButtonText => IsRunning ? "Stop" : "Start";

    partial void OnIsSelectedChanged(bool value) => _selectionChanged?.Invoke(this);

    partial void OnIsBusyChanged(bool value)
    {
        ToggleCommand.NotifyCanExecuteChanged();
        EditCommand.NotifyCanExecuteChanged();
        CloneCommand.NotifyCanExecuteChanged();
        CloudPushCommand.NotifyCanExecuteChanged();
        CloudPullCommand.NotifyCanExecuteChanged();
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
}
