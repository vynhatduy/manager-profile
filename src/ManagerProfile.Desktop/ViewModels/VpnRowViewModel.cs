using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;

namespace ManagerProfile.Desktop.ViewModels;

public sealed partial class VpnRowViewModel : ObservableObject
{
    private readonly Func<VpnRowViewModel, Task>? _checkAction;
    private readonly Action<VpnRowViewModel>? _editAction;
    private readonly Func<VpnRowViewModel, Task>? _deleteAction;

    public VpnRowViewModel(
        VpnProfile entity,
        int usageCount,
        Func<VpnRowViewModel, Task>? checkAction = null,
        Action<VpnRowViewModel>? editAction = null,
        Func<VpnRowViewModel, Task>? deleteAction = null)
    {
        Entity = entity;
        _checkAction = checkAction;
        _editAction = editAction;
        _deleteAction = deleteAction;
        _name = entity.Name;
        _protocol = entity.Protocol;
        _serverAddress = entity.ServerAddress;
        _serverPort = entity.ServerPort;
        _countryCode = entity.CountryCode ?? string.Empty;
        _timezone = entity.Timezone ?? string.Empty;
        _lastCheckedIp = entity.LastCheckedIp ?? string.Empty;
        _latencyMs = entity.LatencyMs;
        _status = entity.Status;
        _usageCount = usageCount;

        CheckLiveCommand = new AsyncRelayCommand(ExecuteCheckAsync, () => !IsChecking);
        EditCommand = new RelayCommand(() => _editAction?.Invoke(this), () => !IsChecking);
        DeleteCommand = new AsyncRelayCommand(ExecuteDeleteAsync, () => !IsChecking);
    }

    public VpnProfile Entity { get; }
    public Guid Id => Entity.Id;
    public IAsyncRelayCommand CheckLiveCommand { get; }
    public IRelayCommand EditCommand { get; }
    public IAsyncRelayCommand DeleteCommand { get; }

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusLabel))]
    private bool _isChecking;

    [ObservableProperty]
    private string _name;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProtocolBadge))]
    private VpnProtocolType _protocol;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Endpoint))]
    private string _serverAddress;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Endpoint))]
    private int _serverPort;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IpAndCountrySummary))]
    private string _countryCode;

    [ObservableProperty]
    private string _timezone;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IpAndCountrySummary))]
    private string _lastCheckedIp;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LatencyDisplay))]
    private int? _latencyMs;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLive))]
    [NotifyPropertyChangedFor(nameof(IsDead))]
    [NotifyPropertyChangedFor(nameof(StatusLabel))]
    [NotifyPropertyChangedFor(nameof(StatusTooltip))]
    private VpnStatus _status;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusTooltip))]
    private string _lastErrorMessage = string.Empty;

    [ObservableProperty]
    private int _usageCount;

    public string ProtocolBadge => FormatProtocolBadge(Protocol);

    public string Endpoint => ServerAddress.Contains(':', StringComparison.Ordinal)
        ? $"[{ServerAddress}]:{ServerPort}"
        : $"{ServerAddress}:{ServerPort}";

    public string IpAndCountrySummary
    {
        get
        {
            if (string.IsNullOrWhiteSpace(LastCheckedIp) && string.IsNullOrWhiteSpace(CountryCode))
            {
                return "—";
            }

            if (string.IsNullOrWhiteSpace(CountryCode))
            {
                return LastCheckedIp;
            }

            return string.IsNullOrWhiteSpace(LastCheckedIp)
                ? CountryCode.ToUpperInvariant()
                : $"{LastCheckedIp} [{CountryCode.ToUpperInvariant()}]";
        }
    }

    public string LatencyDisplay => LatencyMs.HasValue ? $"{LatencyMs.Value} ms" : "—";
    public bool IsLive => Status == VpnStatus.Live;
    public bool IsDead => Status == VpnStatus.Dead;

    public string StatusLabel => IsChecking
        ? "Đang kiểm tra..."
        : Status switch
        {
            VpnStatus.Live => "Live",
            VpnStatus.Dead => "Dead",
            _ => "Chưa rõ",
        };

    public string StatusTooltip => !string.IsNullOrWhiteSpace(LastErrorMessage)
        ? LastErrorMessage
        : Status switch
        {
            VpnStatus.Live => "VPN đang hoạt động (Live).",
            VpnStatus.Dead => "Không kết nối được VPN.",
            _ => "Chưa kiểm tra trạng thái VPN.",
        };

    public void SyncFromEntity()
    {
        Name = Entity.Name;
        Protocol = Entity.Protocol;
        ServerAddress = Entity.ServerAddress;
        ServerPort = Entity.ServerPort;
        CountryCode = Entity.CountryCode ?? string.Empty;
        Timezone = Entity.Timezone ?? string.Empty;
        LastCheckedIp = Entity.LastCheckedIp ?? string.Empty;
        LatencyMs = Entity.LatencyMs;
        Status = Entity.Status;
    }

    partial void OnIsCheckingChanged(bool value)
    {
        CheckLiveCommand.NotifyCanExecuteChanged();
        EditCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
    }

    private Task ExecuteCheckAsync() =>
        _checkAction is not null ? _checkAction(this) : Task.CompletedTask;

    private Task ExecuteDeleteAsync() =>
        _deleteAction is not null ? _deleteAction(this) : Task.CompletedTask;

    public static string FormatProtocolBadge(VpnProtocolType protocol) => protocol switch
    {
        VpnProtocolType.WireGuard => "WG",
        VpnProtocolType.Vless => "VLESS",
        VpnProtocolType.Vmess => "VMess",
        VpnProtocolType.Trojan => "Trojan",
        VpnProtocolType.Shadowsocks => "SS",
        _ => protocol.ToString(),
    };
}
