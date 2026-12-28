using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;

namespace ManagerProfile.Desktop.ViewModels;

public sealed partial class VpnProviderRowViewModel : ObservableObject
{
    private readonly Func<VpnProviderRowViewModel, Task>? _syncAction;
    private readonly Func<VpnProviderRowViewModel, Task>? _deleteAction;

    public VpnProviderRowViewModel(
        VpnProvider entity,
        Func<VpnProviderRowViewModel, Task>? syncAction = null,
        Func<VpnProviderRowViewModel, Task>? deleteAction = null)
    {
        Entity = entity;
        _syncAction = syncAction;
        _deleteAction = deleteAction;
        _lastSyncedAtUtc = entity.LastSyncedAtUtc;
        _lastSyncStatus = entity.LastSyncStatus ?? "Chưa đồng bộ";
        _syncedCount = entity.SyncedCount;

        SyncCommand = new AsyncRelayCommand(ExecuteSyncAsync, () => CanSync);
        DeleteCommand = new AsyncRelayCommand(ExecuteDeleteAsync, () => !IsSyncing);
    }

    public VpnProvider Entity { get; }
    public Guid Id => Entity.Id;
    public string Name => Entity.Name;
    public VpnProviderType ProviderType => Entity.ProviderType;
    public string ProviderTypeLabel => FormatProviderType(Entity.ProviderType);
    public bool CanSync => !IsSyncing && Entity.ProviderType is VpnProviderType.SubscriptionUrl or VpnProviderType.CloudflareWarp or VpnProviderType.Mullvad;

    public IAsyncRelayCommand SyncCommand { get; }
    public IAsyncRelayCommand DeleteCommand { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSync))]
    private bool _isSyncing;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LastSyncedDisplay))]
    private DateTimeOffset? _lastSyncedAtUtc;

    [ObservableProperty]
    private string _lastSyncStatus;

    [ObservableProperty]
    private int _syncedCount;

    public string LastSyncedDisplay => LastSyncedAtUtc.HasValue
        ? LastSyncedAtUtc.Value.ToLocalTime().ToString("dd/MM HH:mm:ss")
        : "Chưa đồng bộ";

    public void SyncFromEntity(VpnProvider updated)
    {
        Entity.LastSyncedAtUtc = updated.LastSyncedAtUtc;
        Entity.LastSyncStatus = updated.LastSyncStatus;
        Entity.SyncedCount = updated.SyncedCount;
        LastSyncedAtUtc = updated.LastSyncedAtUtc;
        LastSyncStatus = updated.LastSyncStatus ?? "Chưa đồng bộ";
        SyncedCount = updated.SyncedCount;
    }

    partial void OnIsSyncingChanged(bool value)
    {
        SyncCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
    }

    private Task ExecuteSyncAsync() =>
        _syncAction is not null ? _syncAction(this) : Task.CompletedTask;

    private Task ExecuteDeleteAsync() =>
        _deleteAction is not null ? _deleteAction(this) : Task.CompletedTask;

    public static string FormatProviderType(VpnProviderType type) => type switch
    {
        VpnProviderType.SubscriptionUrl => "Subscription URL",
        VpnProviderType.CloudflareWarp => "Cloudflare WARP",
        VpnProviderType.ProtonVpn => "ProtonVPN",
        VpnProviderType.Mullvad => "Mullvad",
        _ => "Thủ công",
    };
}
