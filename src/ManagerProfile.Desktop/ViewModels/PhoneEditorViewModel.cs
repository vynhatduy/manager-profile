using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Fingerprint;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Phones;
using ManagerProfile.Core.Proxies;
using ManagerProfile.Desktop.Services;

namespace ManagerProfile.Desktop.ViewModels;

public sealed partial class PhoneTagOptionViewModel : ObservableObject
{
    public PhoneTagOptionViewModel(Tag tag, bool isChecked = false)
    {
        Tag = tag;
        _isChecked = isChecked;
    }

    public Tag Tag { get; }
    public Guid Id => Tag.Id;
    public string Name => Tag.Name;

    [ObservableProperty]
    private bool _isChecked;
}

public sealed partial class PhoneEditorViewModel : ViewModelBase
{
    private readonly IPhoneManagerService _phoneManager;
    private readonly IMobileDeviceSpecGenerator _specGenerator;
    private readonly IProxyRepository _proxyRepository;
    private readonly IGroupRepository _groupRepository;
    private readonly ITagRepository _tagRepository;
    private readonly IPhoneAppCatalogService? _appCatalogService;
    private readonly IPhoneAppPackageManager? _appPackageManager;
    private readonly IVpnProfileRepository? _vpnProfileRepository;
    private readonly IVpnAutoConfigurator? _vpnAutoConfigurator;
    private readonly ICloudflareWarpProvisioner? _warpProvisioner;
    private readonly IVpnCheckerService? _vpnChecker;
    private readonly Func<Task>? _onVpnVaultChanged;
    private readonly Action? _navigateToVpnVaultAction;
    private readonly Func<Task<string?>>? _apkFilePicker;
    private readonly Action? _openSharedApkFolder;
    private readonly Action<Action> _dispatchToUi;

    private IReadOnlyList<(PhoneProviderConfig Config, PhoneProviderCapabilities Capabilities)> _allProviders = [];
    private List<VpnProfile> _allVpns = [];
    private Guid? _editingPhoneId;
    private bool _suppressAutoRegenerate;
    private Func<Task>? _onSavedCallback;

    public PhoneEditorViewModel(
        IPhoneManagerService phoneManager,
        IMobileDeviceSpecGenerator specGenerator,
        IProxyRepository proxyRepository,
        IGroupRepository groupRepository,
        ITagRepository tagRepository,
        Action<Action>? dispatchToUi = null,
        IPhoneAppCatalogService? appCatalogService = null,
        Func<Task<string?>>? apkFilePicker = null,
        IPhoneAppPackageManager? appPackageManager = null,
        Action? openSharedApkFolder = null,
        IVpnProfileRepository? vpnProfileRepository = null,
        IVpnAutoConfigurator? vpnAutoConfigurator = null,
        ICloudflareWarpProvisioner? warpProvisioner = null,
        IVpnCheckerService? vpnChecker = null,
        Func<Task>? onVpnVaultChanged = null,
        Action? navigateToVpnVaultAction = null)
    {
        ArgumentNullException.ThrowIfNull(phoneManager);
        ArgumentNullException.ThrowIfNull(specGenerator);
        ArgumentNullException.ThrowIfNull(proxyRepository);
        ArgumentNullException.ThrowIfNull(groupRepository);
        ArgumentNullException.ThrowIfNull(tagRepository);

        _phoneManager = phoneManager;
        _specGenerator = specGenerator;
        _proxyRepository = proxyRepository;
        _groupRepository = groupRepository;
        _tagRepository = tagRepository;
        _appCatalogService = appCatalogService;
        _appPackageManager = appPackageManager;
        _vpnProfileRepository = vpnProfileRepository;
        _vpnAutoConfigurator = vpnAutoConfigurator;
        _warpProvisioner = warpProvisioner;
        _vpnChecker = vpnChecker;
        _onVpnVaultChanged = onVpnVaultChanged;
        _navigateToVpnVaultAction = navigateToVpnVaultAction;
        _apkFilePicker = apkFilePicker;
        _openSharedApkFolder = openSharedApkFolder;
        _dispatchToUi = dispatchToUi ?? (action => action());
    }

    public event EventHandler<PhoneDrawerSection>? SectionRequested;

    public ObservableCollection<FilterOption<Guid?>> AvailableProviders { get; } = [];
    public ObservableCollection<FilterOption<Guid?>> AvailableGroups { get; } = [];
    public ObservableCollection<FilterOption<ProxyServer?>> AvailableProxies { get; } = [];
    public ObservableCollection<FilterOption<Guid?>> AvailableVpns { get; } = [];
    public ObservableCollection<PhoneTagOptionViewModel> AvailableTags { get; } = [];
    public ObservableCollection<MobileDevicePresetSummary> AvailablePresets { get; } = [];
    public ObservableCollection<PhoneBootstrapAppItemViewModel> BootstrapAppItems { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRamStandard))]
    [NotifyPropertyChangedFor(nameof(IsRamBalanced))]
    [NotifyPropertyChangedFor(nameof(IsRamUltraLow))]
    private PhoneRamOptimizationMode _selectedRamMode = PhoneRamOptimizationMode.Balanced;

    public bool IsRamStandard => SelectedRamMode == PhoneRamOptimizationMode.Standard;
    public bool IsRamBalanced => SelectedRamMode == PhoneRamOptimizationMode.Balanced;
    public bool IsRamUltraLow => SelectedRamMode == PhoneRamOptimizationMode.UltraLowRam;
    public bool HasBootstrapCatalog => BootstrapAppItems.Count > 0;
    public bool CanOpenSharedApkFolder => _openSharedApkFolder is not null || _appPackageManager is not null;
    public string SharedApkDirectoryDisplay => _appPackageManager?.SharedApkRootDirectory ?? string.Empty;

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    private bool _isEditMode;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _dialogTitle = "Tạo Cloud Phone";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBasicSectionActive))]
    [NotifyPropertyChangedFor(nameof(IsProxySectionActive))]
    [NotifyPropertyChangedFor(nameof(IsHardwareSectionActive))]
    private PhoneDrawerSection _activeSection = PhoneDrawerSection.Basic;

    public bool IsBasicSectionActive => ActiveSection == PhoneDrawerSection.Basic;
    public bool IsProxySectionActive => ActiveSection == PhoneDrawerSection.Proxy;
    public bool IsHardwareSectionActive => ActiveSection == PhoneDrawerSection.Hardware;

    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAndroid))]
    [NotifyPropertyChangedFor(nameof(IsIos))]
    [NotifyPropertyChangedFor(nameof(OsSummaryLabel))]
    private PhoneOsType _selectedOs = PhoneOsType.Android;

    public bool IsAndroid => SelectedOs == PhoneOsType.Android;
    public bool IsIos => SelectedOs == PhoneOsType.iOS;
    public string OsSummaryLabel => SelectedOs == PhoneOsType.iOS ? "iOS" : "Android";

    [ObservableProperty]
    private FilterOption<Guid?>? _selectedProviderOption;

    [ObservableProperty]
    private FilterOption<Guid?>? _selectedGroupOption;

    [ObservableProperty]
    private FilterOption<ProxyServer?>? _selectedProxyOption;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNetworkDirect))]
    [NotifyPropertyChangedFor(nameof(IsNetworkProxy))]
    [NotifyPropertyChangedFor(nameof(IsNetworkVpn))]
    private ProfileNetworkMode _networkMode = ProfileNetworkMode.Direct;

    public bool IsNetworkDirect
    {
        get => NetworkMode == ProfileNetworkMode.Direct;
        set { if (value) NetworkMode = ProfileNetworkMode.Direct; }
    }

    public bool IsNetworkProxy
    {
        get => NetworkMode == ProfileNetworkMode.Proxy;
        set { if (value) NetworkMode = ProfileNetworkMode.Proxy; }
    }

    public bool IsNetworkVpn
    {
        get => NetworkMode == ProfileNetworkMode.Vpn;
        set { if (value) NetworkMode = ProfileNetworkMode.Vpn; }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheckSelectedVpn))]
    private FilterOption<Guid?>? _selectedVpnOption;

    [ObservableProperty]
    private bool _useSimulatedSim;

    [ObservableProperty]
    private bool _isSimAdvancedExpanded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVpnStatusMessage))]
    private string _vpnStatusMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVpnError))]
    private string _vpnError = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUseVpnActions))]
    [NotifyPropertyChangedFor(nameof(CanCheckSelectedVpn))]
    private bool _isVpnBusy;

    public bool HasVpnStatusMessage => !string.IsNullOrEmpty(VpnStatusMessage);
    public bool HasVpnError => !string.IsNullOrEmpty(VpnError);
    public bool HasVpnAutoConfigurator => _vpnAutoConfigurator is not null;
    public bool HasWarpProvisioner => _warpProvisioner is not null;
    public bool HasNavigateToVpnVault => _navigateToVpnVaultAction is not null;
    public bool CanUseVpnActions => !IsVpnBusy && !IsBusy;
    public bool CanCheckSelectedVpn => _vpnChecker is not null && !IsVpnBusy && !IsBusy && SelectedVpnOption?.Value is not null;

    [ObservableProperty]
    private string _notes = string.Empty;

    [ObservableProperty]
    private string _seedText = string.Empty;

    [ObservableProperty]
    private MobileDevicePresetSummary? _selectedPreset;

    // Network & GeoIP fields
    [ObservableProperty]
    private string _carrierName = string.Empty;

    [ObservableProperty]
    private string _mcc = string.Empty;

    [ObservableProperty]
    private string _mnc = string.Empty;

    [ObservableProperty]
    private string _latitudeText = "0";

    [ObservableProperty]
    private string _longitudeText = "0";

    [ObservableProperty]
    private string _timezone = string.Empty;

    [ObservableProperty]
    private string _locale = string.Empty;

    [ObservableProperty]
    private string _proxyGeoInfoText = string.Empty;

    // Common hardware summary
    [ObservableProperty]
    private string _hardwareBrand = string.Empty;

    [ObservableProperty]
    private string _hardwareModel = string.Empty;

    [ObservableProperty]
    private string _hardwareDeviceName = string.Empty;

    [ObservableProperty]
    private string _hardwareChipset = string.Empty;

    [ObservableProperty]
    private string _hardwareGpu = string.Empty;

    [ObservableProperty]
    private string _hardwareOsVersion = string.Empty;

    [ObservableProperty]
    private int _hardwareRamGb = 8;

    [ObservableProperty]
    private int _hardwareStorageGb = 128;

    [ObservableProperty]
    private int _hardwareScreenWidth = 1080;

    [ObservableProperty]
    private int _hardwareScreenHeight = 2340;

    [ObservableProperty]
    private int _hardwareDensityDpi = 420;

    [ObservableProperty]
    private double _hardwareScaleFactor = 2.6;

    [ObservableProperty]
    private string _wifiMac = string.Empty;

    [ObservableProperty]
    private string _bluetoothMac = string.Empty;

    // Android-only fields
    [ObservableProperty]
    private string _imei = string.Empty;

    [ObservableProperty]
    private string _androidId = string.Empty;

    [ObservableProperty]
    private string _buildFingerprint = string.Empty;

    [ObservableProperty]
    private string _serialNumber = string.Empty;

    [ObservableProperty]
    private string _securityPatch = string.Empty;

    // iOS-only fields
    [ObservableProperty]
    private string _udid = string.Empty;

    [ObservableProperty]
    private string _idfa = string.Empty;

    [ObservableProperty]
    private string _idfv = string.Empty;

    [ObservableProperty]
    private string _modelIdentifier = string.Empty;

    [ObservableProperty]
    private string _iosSerialNumber = string.Empty;

    // Inline validation state
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNameError))]
    private string _nameError = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSeedError))]
    private string _seedError = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMccError))]
    private string _mccError = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMncError))]
    private string _mncError = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLatitudeError))]
    private string _latitudeError = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLongitudeError))]
    private string _longitudeError = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSpecConsistencyError))]
    private string _specConsistencyError = string.Empty;

    [ObservableProperty]
    private string _validationError = string.Empty;

    [ObservableProperty]
    private bool _canSave = true;

    public bool HasNameError => !string.IsNullOrEmpty(NameError);
    public bool HasSeedError => !string.IsNullOrEmpty(SeedError);
    public bool HasMccError => !string.IsNullOrEmpty(MccError);
    public bool HasMncError => !string.IsNullOrEmpty(MncError);
    public bool HasLatitudeError => !string.IsNullOrEmpty(LatitudeError);
    public bool HasLongitudeError => !string.IsNullOrEmpty(LongitudeError);
    public bool HasSpecConsistencyError => !string.IsNullOrEmpty(SpecConsistencyError);
    public bool HasValidationError => !string.IsNullOrEmpty(ValidationError);
    public string HardwareSummary => $"{HardwareBrand} {HardwareDeviceName} • {HardwareChipset} • {HardwareGpu} • {HardwareRamGb}GB/{HardwareStorageGb}GB • {HardwareScreenWidth}×{HardwareScreenHeight}";

    public async Task OpenForCreateAsync(PhoneOsType defaultOs = PhoneOsType.Android, Func<Task>? onSaved = null)
    {
        _editingPhoneId = null;
        _onSavedCallback = onSaved;
        _suppressAutoRegenerate = true;

        try
        {
            await LoadReferenceDataAsync().ConfigureAwait(false);
            var generatedName = Guid.NewGuid().ToString("D");
            var seed = Random.Shared.Next(1, 999_999);
            var freshSpec = _specGenerator.Generate(defaultOs, seed);

            _dispatchToUi(() =>
            {
                IsEditMode = false;
                DialogTitle = "Tạo Cloud Phone mới";
                ActiveSection = PhoneDrawerSection.Basic;
                Name = generatedName;
                Notes = string.Empty;
                SelectedOs = defaultOs;
                RebuildProvidersForOs(defaultOs, BuiltInPhoneProviders.SimulatedId);
                RebuildPresetsForOs(defaultOs, freshSpec.Model, freshSpec.ModelIdentifier);
                SelectedGroupOption = AvailableGroups.FirstOrDefault();
                SelectedProxyOption = AvailableProxies.FirstOrDefault();
                NetworkMode = ProfileNetworkMode.Direct;
                SelectedVpnOption = AvailableVpns.FirstOrDefault();
                UseSimulatedSim = false;
                IsSimAdvancedExpanded = false;
                VpnStatusMessage = string.Empty;
                VpnError = string.Empty;
                ProxyGeoInfoText = string.Empty;
                foreach (var t in AvailableTags) t.IsChecked = false;
                SeedText = seed.ToString(CultureInfo.InvariantCulture);
                SelectedRamMode = PhoneRamOptimizationMode.Balanced;
                foreach (var app in BootstrapAppItems)
                {
                    app.IsSelected = false;
                    app.SelectedVersion = app.Versions.FirstOrDefault();
                    app.LocalApkPath = string.Empty;
                }
                ApplySpecToFields(freshSpec);
                ValidationError = string.Empty;
                ValidateAll();
                IsOpen = true;
            });
        }
        finally
        {
            _suppressAutoRegenerate = false;
        }
    }

    public async Task OpenForEditAsync(PhoneProfile phone, Func<Task>? onSaved = null)
    {
        ArgumentNullException.ThrowIfNull(phone);
        _editingPhoneId = phone.Id;
        _onSavedCallback = onSaved;
        _suppressAutoRegenerate = true;

        try
        {
            await LoadReferenceDataAsync().ConfigureAwait(false);

            _dispatchToUi(() =>
            {
                IsEditMode = true;
                DialogTitle = $"Chỉnh sửa: {phone.Name}";
                ActiveSection = PhoneDrawerSection.Basic;
                Name = phone.Name;
                Notes = phone.Notes ?? string.Empty;
                SelectedOs = phone.OsType;
                RebuildProvidersForOs(phone.OsType, phone.ProviderId);
                RebuildPresetsForOs(phone.OsType, phone.DeviceSpec.Model, phone.DeviceSpec.ModelIdentifier);
                SelectedGroupOption = AvailableGroups.FirstOrDefault(g => g.Value == phone.GroupId) ?? AvailableGroups.FirstOrDefault();
                SelectedProxyOption = AvailableProxies.FirstOrDefault(p => p.Value?.Id == phone.ProxyId) ?? AvailableProxies.FirstOrDefault();
                NetworkMode = phone.NetworkMode switch
                {
                    ProfileNetworkMode.Vpn => ProfileNetworkMode.Vpn,
                    ProfileNetworkMode.Proxy => ProfileNetworkMode.Proxy,
                    _ when phone.ProxyId.HasValue => ProfileNetworkMode.Proxy,
                    _ => ProfileNetworkMode.Direct,
                };
                SelectedVpnOption = AvailableVpns.FirstOrDefault(v => v.Value == phone.VpnProfileId) ?? AvailableVpns.FirstOrDefault();
                UseSimulatedSim = phone.UseSimulatedSim;
                IsSimAdvancedExpanded = false;
                VpnStatusMessage = string.Empty;
                VpnError = string.Empty;
                UpdateNetworkGeoInfo();
                var tagSet = phone.Tags.ToHashSet();
                foreach (var t in AvailableTags) t.IsChecked = tagSet.Contains(t.Id);
                SeedText = phone.DeviceSpec.Seed > 0 ? phone.DeviceSpec.Seed.ToString(CultureInfo.InvariantCulture) : string.Empty;
                SelectedRamMode = phone.RamMode;
                ApplySavedBootstrapSelections(phone.BootstrapApps);
                ApplySpecToFields(phone.DeviceSpec);
                ValidationError = string.Empty;
                ValidateAll();
                IsOpen = true;
            });
        }
        finally
        {
            _suppressAutoRegenerate = false;
        }
    }

    [RelayCommand]
    public void Close()
    {
        IsOpen = false;
        ValidationError = string.Empty;
    }

    [RelayCommand]
    public void SelectSection(PhoneDrawerSection section)
    {
        ActiveSection = section;
        SectionRequested?.Invoke(this, section);
    }

    [RelayCommand]
    public void SelectOsAndroid() => SwitchOs(PhoneOsType.Android);

    [RelayCommand]
    public void SelectOsIos() => SwitchOs(PhoneOsType.iOS);

    [RelayCommand]
    public void SelectRamStandard() => SelectedRamMode = PhoneRamOptimizationMode.Standard;

    [RelayCommand]
    public void SelectRamBalanced() => SelectedRamMode = PhoneRamOptimizationMode.Balanced;

    [RelayCommand]
    public void SelectRamUltraLow() => SelectedRamMode = PhoneRamOptimizationMode.UltraLowRam;

    [RelayCommand]
    public void SelectNetworkDirect() => NetworkMode = ProfileNetworkMode.Direct;

    [RelayCommand]
    public void SelectNetworkProxy() => NetworkMode = ProfileNetworkMode.Proxy;

    [RelayCommand]
    public void SelectNetworkVpn() => NetworkMode = ProfileNetworkMode.Vpn;

    [RelayCommand]
    public void OpenVpnVault()
    {
        IsOpen = false;
        _navigateToVpnVaultAction?.Invoke();
    }

    [RelayCommand]
    public async Task AutoConfigureVpnOneClickAsync()
    {
        if (_vpnAutoConfigurator is null)
        {
            _dispatchToUi(() => VpnStatusMessage = "Dịch vụ Tự cấu hình VPN 1 chạm chưa được cấu hình.");
            return;
        }

        if (IsVpnBusy || IsBusy)
        {
            return;
        }

        _dispatchToUi(() =>
        {
            NetworkMode = ProfileNetworkMode.Vpn;
            IsVpnBusy = true;
            VpnError = string.Empty;
            VpnStatusMessage = "Đang tự chọn VPN Live ít dùng nhất hoặc tạo mới Cloudflare WARP...";
        });

        try
        {
            var result = await _vpnAutoConfigurator
                .AutoConfigureForProfileAsync(preferExistingLive: true, runLiveCheck: true)
                .ConfigureAwait(false);
            if (!result.Success || result.VpnProfile is null)
            {
                _dispatchToUi(() =>
                {
                    VpnStatusMessage = result.ErrorMessage ?? "Tự cấu hình VPN 1 chạm thất bại.";
                });
                return;
            }

            await ReloadVpnsAndSelectAsync(result.VpnProfile).ConfigureAwait(false);
            _dispatchToUi(() =>
            {
                ApplyVpnGeoIp(result.VpnProfile);
                VpnStatusMessage = result.SourceSummary;
                ValidateAll();
            });

            if (result.CreatedNew)
            {
                await NotifyVpnVaultChangedAsync().ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => VpnStatusMessage = $"Lỗi tự cấu hình VPN: {ex.Message}");
        }
        finally
        {
            _dispatchToUi(() => IsVpnBusy = false);
        }
    }

    [RelayCommand]
    public async Task CreateDedicatedWarpVpnAsync()
    {
        if (_warpProvisioner is null)
        {
            _dispatchToUi(() => VpnStatusMessage = "Dịch vụ tạo nhanh Cloudflare WARP chưa được cấu hình.");
            return;
        }

        if (IsVpnBusy || IsBusy)
        {
            return;
        }

        var suggestedName = string.IsNullOrWhiteSpace(Name) ? null : $"WARP - {Name.Trim()}";
        if (suggestedName is { Length: > 100 })
        {
            suggestedName = suggestedName[..100];
        }

        _dispatchToUi(() =>
        {
            NetworkMode = ProfileNetworkMode.Vpn;
            IsVpnBusy = true;
            VpnError = string.Empty;
            VpnStatusMessage = "Đang sinh khóa X25519 và tạo cấu hình Cloudflare WARP mới...";
        });

        try
        {
            var result = await _warpProvisioner.ProvisionAsync(name: suggestedName).ConfigureAwait(false);
            if (!result.Success || result.VpnProfile is null)
            {
                _dispatchToUi(() => VpnStatusMessage = result.ErrorMessage ?? "Tạo Cloudflare WARP mới thất bại.");
                return;
            }

            await ReloadVpnsAndSelectAsync(result.VpnProfile).ConfigureAwait(false);
            _dispatchToUi(() =>
            {
                ApplyVpnGeoIp(result.VpnProfile);
                VpnStatusMessage = $"Đã tạo & gắn '{result.VpnProfile.Name}' ({result.VpnProfile.ServerAddress}:{result.VpnProfile.ServerPort}).";
                ValidateAll();
            });

            await NotifyVpnVaultChangedAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => VpnStatusMessage = $"Lỗi tạo Cloudflare WARP mới: {ex.Message}");
        }
        finally
        {
            _dispatchToUi(() => IsVpnBusy = false);
        }
    }

    [RelayCommand]
    public async Task CheckSelectedVpnAsync()
    {
        if (_vpnChecker is null || SelectedVpnOption?.Value is not Guid vpnId)
        {
            return;
        }

        _dispatchToUi(() =>
        {
            IsVpnBusy = true;
            VpnStatusMessage = "Đang kiểm tra kết nối VPN...";
        });

        try
        {
            var result = await _vpnChecker.CheckVpnAsync(vpnId).ConfigureAwait(false);
            if (_vpnProfileRepository is not null)
            {
                var updated = await _vpnProfileRepository.GetAllAsync().ConfigureAwait(false);
                _dispatchToUi(() =>
                {
                    _allVpns = updated.ToList();
                    RebuildVpnOptions(vpnId);
                });
            }

            _dispatchToUi(() =>
            {
                if (result.IsOnline)
                {
                    var vpn = _allVpns.FirstOrDefault(v => v.Id == vpnId);
                    if (vpn is not null) ApplyVpnGeoIp(vpn);
                    VpnStatusMessage = $"Kết nối Live: {result.ExitIp ?? "—"} ({result.CountryCode ?? "N/A"}, {result.LatencyMs ?? 0} ms).";
                }
                else
                {
                    VpnStatusMessage = $"Không thể kết nối VPN: {result.ErrorMessage ?? "không phản hồi"}.";
                }
            });
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => VpnStatusMessage = $"Lỗi kiểm tra VPN: {ex.Message}");
        }
        finally
        {
            _dispatchToUi(() => IsVpnBusy = false);
        }
    }

    [RelayCommand]
    public void SelectBasicBootstrapApps()
    {
        foreach (var item in BootstrapAppItems)
        {
            item.IsSelected = item.AppId is "cromite" or "aurora-store" or "fdroid";
        }
    }

    [RelayCommand]
    public void OpenSharedApkFolder()
    {
        if (_appPackageManager is not null)
        {
            try
            {
                Directory.CreateDirectory(_appPackageManager.SharedApkRootDirectory);
            }
            catch
            {
            }
        }

        _openSharedApkFolder?.Invoke();
    }

    [RelayCommand]
    public void ClearBootstrapApps()
    {
        foreach (var item in BootstrapAppItems)
        {
            item.IsSelected = false;
            item.LocalApkPath = string.Empty;
        }
    }

    [RelayCommand]
    public async Task BrowseBootstrapApkAsync(PhoneBootstrapAppItemViewModel? item)
    {
        if (item is null || _apkFilePicker is null) return;
        var selected = await _apkFilePicker().ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(selected))
        {
            _dispatchToUi(() =>
            {
                item.LocalApkPath = selected;
                item.IsSelected = true;
            });
        }
    }

    [RelayCommand]
    public void RandomizeSpec()
    {
        var seed = Random.Shared.Next(1, 999_999);
        SeedText = seed.ToString(CultureInfo.InvariantCulture);
        var (tz, loc) = ResolveProxyTimezoneLocale();
        var spec = _specGenerator.Generate(SelectedOs, seed, preferredBrand: null, timezone: tz, locale: loc);

        _suppressAutoRegenerate = true;
        try
        {
            ApplySpecToFields(spec);
            SelectedPreset = AvailablePresets.FirstOrDefault(p =>
                SelectedOs == PhoneOsType.iOS
                    ? string.Equals(p.ModelIdentifier, spec.ModelIdentifier, StringComparison.OrdinalIgnoreCase)
                    : string.Equals(p.Model, spec.Model, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            _suppressAutoRegenerate = false;
        }

        ValidateAll();
    }

    [RelayCommand]
    public async Task SaveAsync()
    {
        ValidateAll();
        if (!CanSave)
        {
            ValidationError = FirstError();
            OnPropertyChanged(nameof(HasValidationError));
            return;
        }

        IsBusy = true;
        ValidationError = string.Empty;
        OnPropertyChanged(nameof(HasValidationError));

        try
        {
            var spec = BuildCurrentSpec();
            var tagIds = AvailableTags.Where(t => t.IsChecked).Select(t => t.Id).ToArray();
            var providerId = SelectedProviderOption?.Value ?? BuiltInPhoneProviders.SimulatedId;
            var groupId = SelectedGroupOption?.Value;
            var proxyId = NetworkMode == ProfileNetworkMode.Proxy ? SelectedProxyOption?.Value?.Id : null;
            var vpnProfileId = NetworkMode == ProfileNetworkMode.Vpn ? SelectedVpnOption?.Value : null;

            if (IsEditMode && _editingPhoneId.HasValue)
            {
                await _phoneManager.UpdateAsync(_editingPhoneId.Value, new UpdatePhoneProfileRequest
                {
                    Name = Name.Trim(),
                    ProviderId = providerId,
                    ClearGroup = !groupId.HasValue,
                    GroupId = groupId,
                    ClearProxy = !proxyId.HasValue,
                    ProxyId = proxyId,
                    NetworkMode = NetworkMode,
                    ClearVpn = !vpnProfileId.HasValue,
                    VpnProfileId = vpnProfileId,
                    UseSimulatedSim = UseSimulatedSim,
                    TagIds = tagIds,
                    Notes = string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim(),
                    DeviceSpec = spec,
                    RamMode = SelectedRamMode,
                    BootstrapApps = CollectBootstrapSelections(),
                }).ConfigureAwait(false);
            }
            else
            {
                await _phoneManager.CreateAsync(new CreatePhoneProfileRequest
                {
                    Name = Name.Trim(),
                    OsType = SelectedOs,
                    ProviderId = providerId,
                    GroupId = groupId,
                    ProxyId = proxyId,
                    NetworkMode = NetworkMode,
                    VpnProfileId = vpnProfileId,
                    UseSimulatedSim = UseSimulatedSim,
                    TagIds = tagIds,
                    Notes = string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim(),
                    DeviceSpec = spec,
                    RamMode = SelectedRamMode,
                    BootstrapApps = CollectBootstrapSelections(),
                }).ConfigureAwait(false);
            }

            if (_onSavedCallback is not null)
            {
                await _onSavedCallback().ConfigureAwait(false);
            }

            _dispatchToUi(() => IsOpen = false);
        }
        catch (Exception ex)
        {
            _dispatchToUi(() =>
            {
                ValidationError = ex.Message;
                OnPropertyChanged(nameof(HasValidationError));
            });
        }
        finally
        {
            _dispatchToUi(() => IsBusy = false);
        }
    }

    public MobileDeviceSpec BuildCurrentSpec()
    {
        double.TryParse(LatitudeText, NumberStyles.Float, CultureInfo.InvariantCulture, out var lat);
        double.TryParse(LongitudeText, NumberStyles.Float, CultureInfo.InvariantCulture, out var lon);
        int.TryParse(SeedText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seed);

        var normalizedTz = TimezoneLocaleHelper.NormalizeForStorage(Timezone);
        var normalizedLocale = TimezoneLocaleHelper.NormalizeForStorage(Locale);
        var dash = normalizedLocale.IndexOf('-');
        var language = string.IsNullOrEmpty(normalizedLocale)
            ? string.Empty
            : (dash > 0 ? normalizedLocale[..dash] : normalizedLocale).ToLowerInvariant();

        if (SelectedOs == PhoneOsType.iOS)
        {
            return new MobileDeviceSpec
            {
                Seed = seed > 0 ? seed : 1,
                OsType = PhoneOsType.iOS,
                OsVersion = HardwareOsVersion.Trim(),
                Brand = HardwareBrand.Trim(),
                Model = HardwareModel.Trim(),
                DeviceName = HardwareDeviceName.Trim(),
                Chipset = HardwareChipset.Trim(),
                GpuRenderer = HardwareGpu.Trim(),
                RamGb = HardwareRamGb,
                StorageGb = HardwareStorageGb,
                ScreenWidth = HardwareScreenWidth,
                ScreenHeight = HardwareScreenHeight,
                DensityDpi = HardwareDensityDpi,
                ScaleFactor = HardwareScaleFactor,
                WifiMac = WifiMac.Trim(),
                BluetoothMac = BluetoothMac.Trim(),
                CarrierName = CarrierName.Trim(),
                Mcc = Mcc.Trim(),
                Mnc = Mnc.Trim(),
                Latitude = lat,
                Longitude = lon,
                Timezone = normalizedTz,
                Locale = normalizedLocale,
                Language = language,
                // Strict iOS isolation: Android fields always null.
                Imei = null,
                AndroidId = null,
                BuildFingerprint = null,
                SerialNumber = null,
                SecurityPatch = null,
                Udid = Udid.Trim(),
                Idfa = Idfa.Trim(),
                Idfv = Idfv.Trim(),
                ModelIdentifier = ModelIdentifier.Trim(),
                IosSerialNumber = IosSerialNumber.Trim(),
            };
        }

        return new MobileDeviceSpec
        {
            Seed = seed > 0 ? seed : 1,
            OsType = PhoneOsType.Android,
            OsVersion = HardwareOsVersion.Trim(),
            Brand = HardwareBrand.Trim(),
            Model = HardwareModel.Trim(),
            DeviceName = HardwareDeviceName.Trim(),
            Chipset = HardwareChipset.Trim(),
            GpuRenderer = HardwareGpu.Trim(),
            RamGb = HardwareRamGb,
            StorageGb = HardwareStorageGb,
            ScreenWidth = HardwareScreenWidth,
            ScreenHeight = HardwareScreenHeight,
            DensityDpi = HardwareDensityDpi,
            ScaleFactor = HardwareScaleFactor,
            WifiMac = WifiMac.Trim(),
            BluetoothMac = BluetoothMac.Trim(),
            CarrierName = CarrierName.Trim(),
            Mcc = Mcc.Trim(),
            Mnc = Mnc.Trim(),
            Latitude = lat,
            Longitude = lon,
            Timezone = normalizedTz,
            Locale = normalizedLocale,
            Language = language,
            Imei = Imei.Trim(),
            AndroidId = AndroidId.Trim(),
            BuildFingerprint = BuildFingerprint.Trim(),
            SerialNumber = SerialNumber.Trim(),
            SecurityPatch = SecurityPatch.Trim(),
            // Strict Android isolation: iOS fields always null.
            Udid = null,
            Idfa = null,
            Idfv = null,
            ModelIdentifier = null,
            IosSerialNumber = null,
        };
    }

    public void SwitchOs(PhoneOsType nextOs)
    {
        if (IsEditMode || SelectedOs == nextOs)
        {
            return;
        }

        _suppressAutoRegenerate = true;
        try
        {
            SelectedOs = nextOs;
            var seed = int.TryParse(SeedText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed > 0
                ? parsed
                : Random.Shared.Next(1, 999_999);
            SeedText = seed.ToString(CultureInfo.InvariantCulture);

            var (tz, loc) = ResolveProxyTimezoneLocale();
            var spec = _specGenerator.Generate(nextOs, seed, preferredBrand: null, timezone: tz, locale: loc);
            RebuildProvidersForOs(nextOs, SelectedProviderOption?.Value);
            RebuildPresetsForOs(nextOs, spec.Model, spec.ModelIdentifier);
            ApplySpecToFields(spec);
        }
        finally
        {
            _suppressAutoRegenerate = false;
        }

        ValidateAll();
    }

    partial void OnSelectedPresetChanged(MobileDevicePresetSummary? value)
    {
        if (_suppressAutoRegenerate || value is null || value.OsType != SelectedOs)
        {
            return;
        }

        var seed = int.TryParse(SeedText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed > 0
            ? parsed
            : Random.Shared.Next(1, 999_999);
        var (tz, loc) = ResolveProxyTimezoneLocale();
        var spec = MobileDevicePresetCatalog.GenerateForPreset(value, seed, tz, loc);
        ApplySpecToFields(spec);
        ValidateAll();
    }

    partial void OnNetworkModeChanged(ProfileNetworkMode value)
    {
        if (_suppressAutoRegenerate)
        {
            return;
        }

        UpdateNetworkGeoInfo();
        ValidateAll();
    }

    partial void OnSelectedVpnOptionChanged(FilterOption<Guid?>? value)
    {
        if (_suppressAutoRegenerate)
        {
            return;
        }

        if (value?.Value is Guid vpnId)
        {
            var vpn = _allVpns.FirstOrDefault(v => v.Id == vpnId);
            if (vpn is not null)
            {
                ApplyVpnGeoIp(vpn);
            }
        }

        UpdateNetworkGeoInfo();
        ValidateAll();
    }

    partial void OnSelectedProxyOptionChanged(FilterOption<ProxyServer?>? value)
    {
        var proxy = value?.Value;
        UpdateNetworkGeoInfo();
        if (_suppressAutoRegenerate)
        {
            return;
        }

        if (NetworkMode == ProfileNetworkMode.Proxy && proxy is not null && proxy.ProxyType != ProxyType.Direct)
        {
            var tz = TimezoneLocaleHelper.FirstNonEmptyNonAuto(proxy.Timezone);
            var loc = TimezoneLocaleHelper.FirstNonEmptyNonAuto(proxy.Locale, CountryToLocaleMapper.Resolve(proxy.CountryCode));
            if (tz is not null) Timezone = tz;
            if (loc is not null) Locale = loc;
        }
        else if (NetworkMode == ProfileNetworkMode.Direct)
        {
            Timezone = string.Empty;
            Locale = string.Empty;
        }
    }

    partial void OnNameChanged(string value) => ValidateAll();
    partial void OnSeedTextChanged(string value) => ValidateAll();
    partial void OnMccChanged(string value) => ValidateAll();
    partial void OnMncChanged(string value) => ValidateAll();
    partial void OnLatitudeTextChanged(string value) => ValidateAll();
    partial void OnLongitudeTextChanged(string value) => ValidateAll();
    partial void OnImeiChanged(string value) => ValidateAll();
    partial void OnAndroidIdChanged(string value) => ValidateAll();
    partial void OnBuildFingerprintChanged(string value) => ValidateAll();
    partial void OnSerialNumberChanged(string value) => ValidateAll();
    partial void OnSecurityPatchChanged(string value) => ValidateAll();
    partial void OnUdidChanged(string value) => ValidateAll();
    partial void OnIdfaChanged(string value) => ValidateAll();
    partial void OnIdfvChanged(string value) => ValidateAll();
    partial void OnModelIdentifierChanged(string value) => ValidateAll();
    partial void OnIosSerialNumberChanged(string value) => ValidateAll();
    partial void OnWifiMacChanged(string value) => ValidateAll();
    partial void OnBluetoothMacChanged(string value) => ValidateAll();

    private void ValidateAll()
    {
        NameError = InputValidationHelper.ValidateProfileName(Name);
        SeedError = InputValidationHelper.ValidatePhoneSeed(SeedText, out _);
        MccError = InputValidationHelper.ValidateMcc(Mcc);
        MncError = InputValidationHelper.ValidateMnc(Mnc);
        LatitudeError = InputValidationHelper.ValidateLatitude(LatitudeText, out _);
        LongitudeError = InputValidationHelper.ValidateLongitude(LongitudeText, out _);

        var spec = BuildCurrentSpec();
        var violations = _specGenerator.ValidateConsistency(spec);
        SpecConsistencyError = violations.Count > 0 ? string.Join(" • ", violations.Take(3)) : string.Empty;

        VpnError = NetworkMode == ProfileNetworkMode.Vpn && SelectedVpnOption?.Value is null
            ? "Vui lòng chọn một cấu hình VPN từ Kho VPN hoặc bấm Tự cấu hình VPN (1 chạm)."
            : string.Empty;

        CanSave = !HasNameError &&
                  !HasSeedError &&
                  !HasMccError &&
                  !HasMncError &&
                  !HasLatitudeError &&
                  !HasLongitudeError &&
                  !HasSpecConsistencyError &&
                  !HasVpnError;
    }

    private string FirstError() =>
        new[] { NameError, VpnError, SeedError, MccError, MncError, LatitudeError, LongitudeError, SpecConsistencyError }
            .FirstOrDefault(e => !string.IsNullOrEmpty(e)) ?? "Vui lòng kiểm tra lại dữ liệu nhập.";

    private async Task LoadReferenceDataAsync()
    {
        _allProviders = await _phoneManager.GetProvidersAsync().ConfigureAwait(false);
        var groups = await _groupRepository.GetAllAsync().ConfigureAwait(false);
        var tags = await _tagRepository.GetAllAsync().ConfigureAwait(false);
        var proxies = await _proxyRepository.GetAllAsync().ConfigureAwait(false);
        var vpns = _vpnProfileRepository is not null
            ? await _vpnProfileRepository.GetAllAsync().ConfigureAwait(false)
            : [];
        IReadOnlyList<PhoneAppCatalogItem> catalog = _appCatalogService is not null
            ? await _appCatalogService.GetCatalogAsync().ConfigureAwait(false)
            : [];

        _dispatchToUi(() =>
        {
            AvailableGroups.Clear();
            AvailableGroups.Add(new FilterOption<Guid?>("Không có nhóm", null));
            foreach (var g in groups) AvailableGroups.Add(new FilterOption<Guid?>(g.Name, g.Id));

            AvailableProxies.Clear();
            AvailableProxies.Add(new FilterOption<ProxyServer?>("Không chọn Proxy", null));
            foreach (var p in proxies.Where(x => x.ProxyType != ProxyType.Direct))
            {
                var label = string.IsNullOrWhiteSpace(p.Name) ? $"{p.ProxyType} {p.Host}:{p.Port}" : $"{p.Name} ({p.Host}:{p.Port})";
                AvailableProxies.Add(new FilterOption<ProxyServer?>(label, p));
            }

            _allVpns = vpns.ToList();
            RebuildVpnOptions(SelectedVpnOption?.Value);

            AvailableTags.Clear();
            foreach (var t in tags) AvailableTags.Add(new PhoneTagOptionViewModel(t));

            BootstrapAppItems.Clear();
            foreach (var item in catalog)
            {
                var sharedPath = _appPackageManager?.FindLocalSharedPackage(item.PackageId);
                BootstrapAppItems.Add(new PhoneBootstrapAppItemViewModel(item, sharedPath));
            }
            OnPropertyChanged(nameof(HasBootstrapCatalog));
            OnPropertyChanged(nameof(CanOpenSharedApkFolder));
            OnPropertyChanged(nameof(SharedApkDirectoryDisplay));
        });
    }

    private IReadOnlyList<PhoneBootstrapAppSelection> CollectBootstrapSelections() =>
        BootstrapAppItems
            .Where(i => i.IsSelected)
            .Select(i => i.ToSelection())
            .ToArray();

    private void ApplySavedBootstrapSelections(IReadOnlyList<PhoneBootstrapAppSelection> saved)
    {
        var map = saved.ToDictionary(s => s.PackageId, StringComparer.OrdinalIgnoreCase);
        foreach (var item in BootstrapAppItems)
        {
            if (map.TryGetValue(item.PackageId, out var sel))
            {
                item.IsSelected = true;
                item.SelectedVersion = item.Versions.FirstOrDefault(v =>
                    string.Equals(v.VersionName, sel.VersionName, StringComparison.OrdinalIgnoreCase))
                    ?? item.Versions.FirstOrDefault();
                item.LocalApkPath = sel.LocalApkPath ?? string.Empty;
            }
            else
            {
                item.IsSelected = false;
                item.SelectedVersion = item.Versions.FirstOrDefault();
                item.LocalApkPath = string.Empty;
            }
        }
    }

    private void RebuildProvidersForOs(PhoneOsType osType, Guid? preferredId)
    {
        AvailableProviders.Clear();
        foreach (var (config, caps) in _allProviders)
        {
            if (!caps.SupportsOs(osType))
            {
                continue;
            }

            var isReady = config.IsEnabled &&
                          (config.ProviderType == PhoneProviderType.Simulated ||
                           config.ProviderType == PhoneProviderType.RedroidDocker);
            var tag = isReady ? "Sẵn sàng" : "Giai đoạn 2";
            AvailableProviders.Add(new FilterOption<Guid?>($"{config.Name} [{tag}]", config.Id));
        }

        SelectedProviderOption = AvailableProviders.FirstOrDefault(p => p.Value == preferredId)
            ?? AvailableProviders.FirstOrDefault(p => p.Value == BuiltInPhoneProviders.SimulatedId)
            ?? AvailableProviders.FirstOrDefault();
    }

    private void RebuildPresetsForOs(PhoneOsType osType, string? model, string? modelIdentifier)
    {
        AvailablePresets.Clear();
        foreach (var preset in MobileDevicePresetCatalog.GetPresets(osType))
        {
            AvailablePresets.Add(preset);
        }

        SelectedPreset = AvailablePresets.FirstOrDefault(p =>
            osType == PhoneOsType.iOS
                ? string.Equals(p.ModelIdentifier, modelIdentifier, StringComparison.OrdinalIgnoreCase)
                : string.Equals(p.Model, model, StringComparison.OrdinalIgnoreCase))
            ?? AvailablePresets.FirstOrDefault();
    }

    private void ApplySpecToFields(MobileDeviceSpec spec)
    {
        HardwareBrand = spec.Brand;
        HardwareModel = spec.Model;
        HardwareDeviceName = spec.DeviceName;
        HardwareChipset = spec.Chipset;
        HardwareGpu = spec.GpuRenderer;
        HardwareOsVersion = spec.OsVersion;
        HardwareRamGb = spec.RamGb;
        HardwareStorageGb = spec.StorageGb;
        HardwareScreenWidth = spec.ScreenWidth;
        HardwareScreenHeight = spec.ScreenHeight;
        HardwareDensityDpi = spec.DensityDpi;
        HardwareScaleFactor = spec.ScaleFactor;
        WifiMac = spec.WifiMac;
        BluetoothMac = spec.BluetoothMac;
        CarrierName = spec.CarrierName;
        Mcc = spec.Mcc;
        Mnc = spec.Mnc;
        LatitudeText = spec.Latitude.ToString("0.######", CultureInfo.InvariantCulture);
        LongitudeText = spec.Longitude.ToString("0.######", CultureInfo.InvariantCulture);
        Timezone = spec.Timezone;
        Locale = spec.Locale;

        if (spec.OsType == PhoneOsType.Android)
        {
            Imei = spec.Imei ?? string.Empty;
            AndroidId = spec.AndroidId ?? string.Empty;
            BuildFingerprint = spec.BuildFingerprint ?? string.Empty;
            SerialNumber = spec.SerialNumber ?? string.Empty;
            SecurityPatch = spec.SecurityPatch ?? string.Empty;

            // Clear iOS fields so no stale cross-OS data ever appears.
            Udid = string.Empty;
            Idfa = string.Empty;
            Idfv = string.Empty;
            ModelIdentifier = string.Empty;
            IosSerialNumber = string.Empty;
        }
        else
        {
            // Clear Android fields so no stale cross-OS data ever appears.
            Imei = string.Empty;
            AndroidId = string.Empty;
            BuildFingerprint = string.Empty;
            SerialNumber = string.Empty;
            SecurityPatch = string.Empty;

            Udid = spec.Udid ?? string.Empty;
            Idfa = spec.Idfa ?? string.Empty;
            Idfv = spec.Idfv ?? string.Empty;
            ModelIdentifier = spec.ModelIdentifier ?? string.Empty;
            IosSerialNumber = spec.IosSerialNumber ?? string.Empty;
        }

        OnPropertyChanged(nameof(HardwareSummary));
    }

    private void RebuildVpnOptions(Guid? selectedId)
    {
        AvailableVpns.Clear();
        AvailableVpns.Add(new FilterOption<Guid?>("— Chọn cấu hình VPN —", null));
        foreach (var vpn in _allVpns)
        {
            var statusTag = vpn.Status switch
            {
                VpnStatus.Live => vpn.LatencyMs.HasValue ? $"Live • {vpn.LatencyMs.Value} ms" : "Live",
                VpnStatus.Dead => "Dead",
                _ => "Chưa rõ",
            };
            var proto = VpnNetworkLabelFormatter.FormatProtocolShort(vpn.Protocol);
            var cc = string.IsNullOrWhiteSpace(vpn.CountryCode) ? "" : $" • {vpn.CountryCode.ToUpperInvariant()}";
            AvailableVpns.Add(new FilterOption<Guid?>($"{vpn.Name} [{proto}{cc} • {statusTag}]", vpn.Id));
        }

        SelectedVpnOption = AvailableVpns.FirstOrDefault(v => v.Value == selectedId) ?? AvailableVpns.FirstOrDefault();
    }

    private async Task ReloadVpnsAndSelectAsync(VpnProfile fallbackProfile)
    {
        var updated = _vpnProfileRepository is not null
            ? await _vpnProfileRepository.GetAllAsync().ConfigureAwait(false)
            : [fallbackProfile];
        _dispatchToUi(() =>
        {
            _allVpns = updated.ToList();
            if (_allVpns.All(v => v.Id != fallbackProfile.Id))
            {
                _allVpns.Add(fallbackProfile);
            }

            NetworkMode = ProfileNetworkMode.Vpn;
            RebuildVpnOptions(fallbackProfile.Id);
        });
    }

    private async Task NotifyVpnVaultChangedAsync()
    {
        if (_onVpnVaultChanged is null)
        {
            return;
        }

        try
        {
            await _onVpnVaultChanged().ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private void ApplyVpnGeoIp(VpnProfile vpn)
    {
        var tz = TimezoneLocaleHelper.FirstNonEmptyNonAuto(vpn.Timezone);
        var loc = TimezoneLocaleHelper.FirstNonEmptyNonAuto(vpn.Locale, CountryToLocaleMapper.Resolve(vpn.CountryCode));
        if (tz is not null) Timezone = tz;
        if (loc is not null) Locale = loc;
    }

    private (string? Timezone, string? Locale) ResolveProxyTimezoneLocale()
    {
        if (NetworkMode == ProfileNetworkMode.Vpn && SelectedVpnOption?.Value is Guid vpnId)
        {
            var vpn = _allVpns.FirstOrDefault(v => v.Id == vpnId);
            if (vpn is not null)
            {
                return (
                    TimezoneLocaleHelper.FirstNonEmptyNonAuto(vpn.Timezone),
                    TimezoneLocaleHelper.FirstNonEmptyNonAuto(vpn.Locale, CountryToLocaleMapper.Resolve(vpn.CountryCode)));
            }
        }

        if (NetworkMode != ProfileNetworkMode.Proxy)
        {
            return (null, null);
        }

        var proxy = SelectedProxyOption?.Value;
        if (proxy is null || proxy.ProxyType == ProxyType.Direct)
        {
            return (null, null);
        }

        return (
            TimezoneLocaleHelper.FirstNonEmptyNonAuto(proxy.Timezone),
            TimezoneLocaleHelper.FirstNonEmptyNonAuto(proxy.Locale, CountryToLocaleMapper.Resolve(proxy.CountryCode)));
    }

    private void UpdateNetworkGeoInfo()
    {
        if (NetworkMode == ProfileNetworkMode.Vpn)
        {
            var vpn = SelectedVpnOption?.Value is Guid vpnId
                ? _allVpns.FirstOrDefault(v => v.Id == vpnId)
                : null;
            if (vpn is null)
            {
                ProxyGeoInfoText = "Chế độ VPN — chọn cấu hình từ Kho VPN hoặc bấm Tự cấu hình VPN (1 chạm). Kill-Switch bật mặc định.";
                return;
            }

            var tz = TimezoneLocaleHelper.FirstNonEmptyNonAuto(vpn.Timezone) ?? "Chưa xác định";
            var cc = string.IsNullOrWhiteSpace(vpn.CountryCode) ? "—" : vpn.CountryCode.ToUpperInvariant();
            ProxyGeoInfoText = $"GeoIP VPN ({VpnNetworkLabelFormatter.FormatVpnBadge(vpn)}): Quốc gia {cc} • Timezone: {tz}";
            return;
        }

        if (NetworkMode == ProfileNetworkMode.Proxy)
        {
            var proxy = SelectedProxyOption?.Value;
            if (proxy is null || proxy.ProxyType == ProxyType.Direct)
            {
                ProxyGeoInfoText = "Chế độ Proxy — chọn Proxy từ kho để đồng bộ Timezone/Locale tự động.";
                return;
            }

            var tz = TimezoneLocaleHelper.FirstNonEmptyNonAuto(proxy.Timezone) ?? "Chưa xác định";
            var cc = string.IsNullOrWhiteSpace(proxy.CountryCode) ? "—" : proxy.CountryCode.ToUpperInvariant();
            ProxyGeoInfoText = $"GeoIP Proxy: Quốc gia {cc} • Timezone: {tz}";
            return;
        }

        ProxyGeoInfoText = "Kết nối trực tiếp — Timezone/Locale giữ trống (Auto) hoặc tùy chỉnh tay.";
    }
}
