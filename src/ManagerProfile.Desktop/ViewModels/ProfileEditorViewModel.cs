using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Fingerprint;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Launching;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Proxies;
using ManagerProfile.Core.Vpn;
using ManagerProfile.Desktop.Services;

namespace ManagerProfile.Desktop.ViewModels;

public sealed partial class ProfileEditorViewModel : ViewModelBase
{
    public const string BraveShieldsSettingPrefix = "brave.disable_shields.";
    public const string CloudOptInSettingPrefix = "cloud.profile_optin.";
    public const int MaxNameLength = 100;

    private readonly IProfileRepository _profileRepository;
    private readonly IGroupRepository _groupRepository;
    private readonly ITagRepository _tagRepository;
    private readonly IProxyRepository _proxyRepository;
    private readonly IVpnProfileRepository? _vpnProfileRepository;
    private readonly IVpnCheckerService? _vpnChecker;
    private readonly IVpnAutoConfigurator? _vpnAutoConfigurator;
    private readonly ICloudflareWarpProvisioner? _warpProvisioner;
    private readonly IVpnConfigParser _vpnConfigParser;
    private readonly Func<Task>? _onVpnVaultChanged;
    private readonly Action? _navigateToVpnVaultAction;
    private bool _vpnChangedDuringEdit;
    private readonly IBrowserCoreRepository _coreRepository;
    private readonly IExtensionRepository _extensionRepository;
    private readonly IAppSettingsRepository _settingsRepository;
    private readonly IProfileStorageService _profileStorage;
    private readonly IFingerprintGenerator _fingerprintGenerator;
    private readonly IAutoProfileConfigurator? _autoProfileConfigurator;
    private readonly IBrowserDependencyService? _browserDependencyService;
    private readonly Func<string, Task<bool>>? _clipboardWriter;
    private double _canvasNoiseSeed = 0.5;
    private double _audioNoiseSeed = 0.5;
    private double _clientRectsNoiseSeed = 0.5;
    private readonly Func<Task>? _onSaved;
    private readonly Action<Action> _dispatchToUi;

    private List<BrowserCore> _allCores = [];
    private List<ProxyServer> _allProxies = [];
    private List<VpnProfile> _allVpns = [];
    private string? _timezoneAutoFilledFromProxy;
    private string? _localeAutoFilledFromProxy;
    private FingerprintProfile? _currentFingerprint;
    private BrowserEngineType _sourceEngine;
    private bool _suppressEngineSideEffects;

    public ProfileEditorViewModel(
        IProfileRepository profileRepository,
        IGroupRepository groupRepository,
        ITagRepository tagRepository,
        IProxyRepository proxyRepository,
        IBrowserCoreRepository coreRepository,
        IExtensionRepository extensionRepository,
        IAppSettingsRepository settingsRepository,
        IProfileStorageService profileStorage,
        IFingerprintGenerator fingerprintGenerator,
        Func<Task>? onSaved = null,
        Action<Action>? dispatchToUi = null,
        IAutoProfileConfigurator? autoProfileConfigurator = null,
        IBrowserDependencyService? browserDependencyService = null,
        Func<string, Task<bool>>? clipboardWriter = null,
        IVpnProfileRepository? vpnProfileRepository = null,
        IVpnCheckerService? vpnChecker = null,
        Action? navigateToVpnVaultAction = null,
        IVpnAutoConfigurator? vpnAutoConfigurator = null,
        ICloudflareWarpProvisioner? warpProvisioner = null,
        IVpnConfigParser? vpnConfigParser = null,
        Func<Task>? onVpnVaultChanged = null)
    {
        ArgumentNullException.ThrowIfNull(profileRepository);
        ArgumentNullException.ThrowIfNull(groupRepository);
        ArgumentNullException.ThrowIfNull(tagRepository);
        ArgumentNullException.ThrowIfNull(proxyRepository);
        ArgumentNullException.ThrowIfNull(coreRepository);
        ArgumentNullException.ThrowIfNull(extensionRepository);
        ArgumentNullException.ThrowIfNull(settingsRepository);
        ArgumentNullException.ThrowIfNull(profileStorage);
        ArgumentNullException.ThrowIfNull(fingerprintGenerator);

        _profileRepository = profileRepository;
        _groupRepository = groupRepository;
        _tagRepository = tagRepository;
        _proxyRepository = proxyRepository;
        _vpnProfileRepository = vpnProfileRepository;
        _vpnChecker = vpnChecker;
        _vpnAutoConfigurator = vpnAutoConfigurator;
        _warpProvisioner = warpProvisioner;
        _vpnConfigParser = vpnConfigParser ?? VpnConfigParser.Instance;
        _onVpnVaultChanged = onVpnVaultChanged;
        _navigateToVpnVaultAction = navigateToVpnVaultAction;
        _coreRepository = coreRepository;
        _extensionRepository = extensionRepository;
        _settingsRepository = settingsRepository;
        _profileStorage = profileStorage;
        _fingerprintGenerator = fingerprintGenerator;
        _autoProfileConfigurator = autoProfileConfigurator;
        _browserDependencyService = browserDependencyService;
        _clipboardWriter = clipboardWriter;
        _onSaved = onSaved;
        _dispatchToUi = dispatchToUi ?? (action => action());

        EngineOptions =
        [
            new("Core nhẹ", BrowserEngineType.PortableChromium),
            new("Chrome", BrowserEngineType.Chrome),
            new("Edge", BrowserEngineType.Edge),
            new("Brave", BrowserEngineType.Brave),
            new("Cốc Cốc", BrowserEngineType.CocCoc),
        ];

        OsOptions =
        [
            new("Windows", FingerprintOs.Windows),
            new("macOS", FingerprintOs.MacOS),
            new("Linux", FingerprintOs.Linux),
        ];

        InlineVpnTemplateOptions = VpnConfigTemplates.All
            .Select(t => new FilterOption<VpnConfigTemplate>(t.Name, t))
            .ToArray();
        _selectedInlineVpnTemplate = InlineVpnTemplateOptions.FirstOrDefault();

        QuickProxyTypeOptions =
        [
            new("HTTP", ProxyType.Http),
            new("HTTPS", ProxyType.Https),
            new("SOCKS5", ProxyType.Socks5),
        ];

        WebRtcPolicyOptions =
        [
            new("Chặn UDP không qua Proxy", WebRtcPolicy.DisableNonProxiedUdp),
            new("Chỉ đi qua Proxy", WebRtcPolicy.ProxyOnly),
            new("Tắt hoàn toàn", WebRtcPolicy.Disabled),
            new("Mặc định", WebRtcPolicy.Default),
        ];

        DeviceMemoryOptions = [2, 4, 8, 16];

        CookieFormatOptions =
        [
            new("JSON (EditThisCookie / Playwright)", CookieFormat.Json),
            new("Netscape (cookies.txt)", CookieFormat.Netscape),
        ];

        CpuPriorityOptions =
        [
            new("Bình thường (Normal)", ProcessCpuPriority.Normal),
            new("Thấp hơn (Below Normal)", ProcessCpuPriority.BelowNormal),
            new("Nhàn rỗi (Idle)", ProcessCpuPriority.Idle),
        ];

        RamOptimizationModeOptions =
        [
            new("Tiêu chuẩn", RamOptimizationMode.Standard),
            new("Cân bằng (Khuyên dùng)", RamOptimizationMode.Balanced),
            new("Siêu tiết kiệm", RamOptimizationMode.UltraLowRam),
        ];

        _selectedEngineOption = EngineOptions.First(o => o.Value == BrowserEngineType.Chrome);
        _selectedOsOption = OsOptions[0];
        _selectedQuickProxyTypeOption = QuickProxyTypeOptions[0];
        _selectedWebRtcOption = WebRtcPolicyOptions[0];
        _selectedCookieFormatOption = CookieFormatOptions[0];
        _selectedCpuPriorityOption = CpuPriorityOptions[0];
        _selectedRamOptimizationModeOption = RamOptimizationModeOptions[1]; // Balanced default
    }

    public event EventHandler<DrawerSection>? SectionRequested;

    public static string GetBraveShieldsSettingKey(Guid profileId) => $"{BraveShieldsSettingPrefix}{profileId:D}";
    public static string GetCloudOptInSettingKey(Guid profileId) => $"{CloudOptInSettingPrefix}{profileId:D}";

    public IReadOnlyList<FilterOption<BrowserEngineType>> EngineOptions { get; }
    public IReadOnlyList<FilterOption<FingerprintOs>> OsOptions { get; }
    public IReadOnlyList<FilterOption<ProxyType>> QuickProxyTypeOptions { get; }
    public IReadOnlyList<FilterOption<WebRtcPolicy>> WebRtcPolicyOptions { get; }
    public IReadOnlyList<int> DeviceMemoryOptions { get; }
    public IReadOnlyList<FilterOption<CookieFormat>> CookieFormatOptions { get; }
    public IReadOnlyList<FilterOption<ProcessCpuPriority>> CpuPriorityOptions { get; }
    public IReadOnlyList<FilterOption<RamOptimizationMode>> RamOptimizationModeOptions { get; }

    public ObservableCollection<FilterOption<Guid?>> GroupOptions { get; } = [];
    public ObservableCollection<FilterOption<Guid?>> ProxyOptions { get; } = [];
    public ObservableCollection<FilterOption<Guid?>> VpnOptions { get; } = [];
    public IReadOnlyList<FilterOption<VpnConfigTemplate>> InlineVpnTemplateOptions { get; }
    public ObservableCollection<FilterOption<Guid?>> PortableCoreOptions { get; } = [];
    public ObservableCollection<SelectableGuidItem> TagOptions { get; } = [];
    public ObservableCollection<SelectableGuidItem> ExtensionOptions { get; } = [];

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBasicActive))]
    [NotifyPropertyChangedFor(nameof(IsCookieActive))]
    [NotifyPropertyChangedFor(nameof(IsProxyActive))]
    [NotifyPropertyChangedFor(nameof(IsPreferenceActive))]
    [NotifyPropertyChangedFor(nameof(IsFingerprintActive))]
    private DrawerSection _activeSection = DrawerSection.Basic;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEditingUuid))]
    private ProfileEditorMode _mode = ProfileEditorMode.Create;

    [ObservableProperty]
    private string _title = "Tạo hồ sơ mới";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EditingUuidText))]
    [NotifyPropertyChangedFor(nameof(ShowEditingUuid))]
    private Guid? _editingProfileId;

    [ObservableProperty]
    private Guid? _sourceProfileId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NameLength))]
    [NotifyPropertyChangedFor(nameof(NameCounterText))]
    [NotifyPropertyChangedFor(nameof(NameError))]
    [NotifyPropertyChangedFor(nameof(HasNameError))]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    private string _name = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedEngine))]
    [NotifyPropertyChangedFor(nameof(IsPortableCoreSelected))]
    [NotifyPropertyChangedFor(nameof(IsBraveSelected))]
    [NotifyPropertyChangedFor(nameof(IsEnginePortable))]
    [NotifyPropertyChangedFor(nameof(IsEngineChrome))]
    [NotifyPropertyChangedFor(nameof(IsEngineEdge))]
    [NotifyPropertyChangedFor(nameof(IsEngineBrave))]
    [NotifyPropertyChangedFor(nameof(IsEngineCocCoc))]
    [NotifyPropertyChangedFor(nameof(FingerprintSummaryChips))]
    private FilterOption<BrowserEngineType> _selectedEngineOption;

    [ObservableProperty]
    private FilterOption<Guid?>? _selectedPortableCoreOption;

    [ObservableProperty]
    private FilterOption<Guid?>? _selectedGroupOption;

    [ObservableProperty]
    private FilterOption<Guid?>? _selectedProxyOption;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheckSelectedVpn))]
    private FilterOption<Guid?>? _selectedVpnOption;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNetworkDirect))]
    [NotifyPropertyChangedFor(nameof(IsNetworkProxy))]
    [NotifyPropertyChangedFor(nameof(IsNetworkVpn))]
    [NotifyPropertyChangedFor(nameof(QuickProxyHostError))]
    [NotifyPropertyChangedFor(nameof(HasQuickProxyHostError))]
    [NotifyPropertyChangedFor(nameof(QuickProxyPortError))]
    [NotifyPropertyChangedFor(nameof(HasQuickProxyPortError))]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    private ProfileNetworkMode _networkMode = ProfileNetworkMode.Direct;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheckSelectedVpn))]
    [NotifyPropertyChangedFor(nameof(CanAutoConfigureVpn))]
    [NotifyPropertyChangedFor(nameof(CanCreateDedicatedWarp))]
    [NotifyPropertyChangedFor(nameof(CanCreateInlineVpn))]
    private bool _isCheckingVpn;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheckSelectedVpn))]
    [NotifyPropertyChangedFor(nameof(CanAutoConfigureVpn))]
    [NotifyPropertyChangedFor(nameof(CanCreateDedicatedWarp))]
    [NotifyPropertyChangedFor(nameof(CanCreateInlineVpn))]
    private bool _isCreatingDedicatedWarp;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheckSelectedVpn))]
    [NotifyPropertyChangedFor(nameof(CanAutoConfigureVpn))]
    [NotifyPropertyChangedFor(nameof(CanCreateDedicatedWarp))]
    [NotifyPropertyChangedFor(nameof(CanCreateInlineVpn))]
    private bool _isCreatingInlineVpn;

    [ObservableProperty]
    private bool _isInlineVpnCreatorOpen;

    [ObservableProperty]
    private string _inlineVpnName = string.Empty;

    [ObservableProperty]
    private string _inlineVpnRawConfig = string.Empty;

    [ObservableProperty]
    private FilterOption<VpnConfigTemplate>? _selectedInlineVpnTemplate;

    [ObservableProperty]
    private bool _inlineVpnCheckLiveAfterCreate;

    [ObservableProperty]
    private string _inlineVpnStatusMessage = string.Empty;

    [ObservableProperty]
    private string _inlineVpnErrorMessage = string.Empty;

    [ObservableProperty]
    private string _vpnCheckMessage = string.Empty;

    public bool HasNoVpns => _allVpns.Count == 0;
    public bool HasVpnAutoConfigurator => _vpnAutoConfigurator is not null;
    public bool HasWarpProvisioner => _warpProvisioner is not null;
    public bool HasInlineVpnCreator => _vpnProfileRepository is not null;
    public bool CanCheckSelectedVpn => _vpnChecker is not null && SelectedVpnOption?.Value is not null && !IsCheckingVpn && !IsCreatingDedicatedWarp && !IsCreatingInlineVpn;
    public bool CanAutoConfigureVpn => _vpnAutoConfigurator is not null && !IsCheckingVpn && !IsCreatingDedicatedWarp && !IsCreatingInlineVpn;
    public bool CanCreateDedicatedWarp => _warpProvisioner is not null && !IsCheckingVpn && !IsCreatingDedicatedWarp && !IsCreatingInlineVpn;
    public bool CanCreateInlineVpn => _vpnProfileRepository is not null && !IsCheckingVpn && !IsCreatingDedicatedWarp && !IsCreatingInlineVpn;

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
    [NotifyPropertyChangedFor(nameof(IsProxyDirect))]
    [NotifyPropertyChangedFor(nameof(IsProxyFromPool))]
    [NotifyPropertyChangedFor(nameof(IsProxyQuickManual))]
    [NotifyPropertyChangedFor(nameof(QuickProxyHostError))]
    [NotifyPropertyChangedFor(nameof(HasQuickProxyHostError))]
    [NotifyPropertyChangedFor(nameof(QuickProxyPortError))]
    [NotifyPropertyChangedFor(nameof(HasQuickProxyPortError))]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    private ProxyInputMode _proxyMode = ProxyInputMode.Direct;

    [ObservableProperty]
    private FilterOption<ProxyType> _selectedQuickProxyTypeOption;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QuickProxyHostError))]
    [NotifyPropertyChangedFor(nameof(HasQuickProxyHostError))]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    private string _quickProxyHost = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QuickProxyPortError))]
    [NotifyPropertyChangedFor(nameof(HasQuickProxyPortError))]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    private string _quickProxyPortText = string.Empty;

    [ObservableProperty]
    private string _quickProxyUsername = string.Empty;

    [ObservableProperty]
    private string _quickProxyPassword = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOsWindows))]
    [NotifyPropertyChangedFor(nameof(IsOsMacOs))]
    [NotifyPropertyChangedFor(nameof(IsOsLinux))]
    [NotifyPropertyChangedFor(nameof(FingerprintSummaryChips))]
    private FilterOption<FingerprintOs> _selectedOsOption;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FingerprintSummaryChips))]
    private FilterOption<WebRtcPolicy> _selectedWebRtcOption;

    [ObservableProperty]
    private bool _disableBraveShieldsAndRewards = true;

    [ObservableProperty]
    private string _fingerprintSeed = string.Empty;

    [ObservableProperty]
    private string _userAgent = string.Empty;

    [ObservableProperty]
    private string _webGlVendor = string.Empty;

    [ObservableProperty]
    private string _webGlRenderer = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCanvasNoise))]
    [NotifyPropertyChangedFor(nameof(IsCanvasReal))]
    [NotifyPropertyChangedFor(nameof(FingerprintSummaryChips))]
    private string _canvasNoiseText = "0.5";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAudioNoise))]
    [NotifyPropertyChangedFor(nameof(IsAudioReal))]
    [NotifyPropertyChangedFor(nameof(FingerprintSummaryChips))]
    private string _audioNoiseText = "0.5";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsClientRectsNoise))]
    [NotifyPropertyChangedFor(nameof(IsClientRectsReal))]
    [NotifyPropertyChangedFor(nameof(FingerprintSummaryChips))]
    private string _clientRectsNoiseText = "0.5";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FingerprintSummaryChips))]
    private int _hardwareConcurrency = 8;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FingerprintSummaryChips))]
    private int _deviceMemoryGb = 8;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FingerprintSummaryChips))]
    private string _timezone = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FingerprintSummaryChips))]
    private string _locale = string.Empty;

    [ObservableProperty]
    private string _startupUrl = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StartupUrlsError))]
    [NotifyPropertyChangedFor(nameof(HasStartupUrlsError))]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    private string _startupUrlsText = string.Empty;

    [ObservableProperty]
    private string _startupUrlsHint = string.Empty;

    [ObservableProperty]
    private string _notes = string.Empty;

    [ObservableProperty]
    private string _cookieContentText = string.Empty;

    [ObservableProperty]
    private FilterOption<CookieFormat> _selectedCookieFormatOption;

    [ObservableProperty]
    private string _cookieFilePath = string.Empty;

    [ObservableProperty]
    private string _cookieStatusMessage = string.Empty;

    [ObservableProperty]
    private string _validationError = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    private bool _isSaving;

    // Preserved for legacy Task45UxPolishUiTests compatibility.
    [ObservableProperty]
    private bool _isAdvancedExpanded;

    [ObservableProperty]
    private bool _isMoreLoadingSettingsExpanded;

    [ObservableProperty]
    private bool _cloudSyncOptIn;

    [ObservableProperty]
    private string _autoConfigMessage = string.Empty;

    [ObservableProperty]
    private string _engineReadinessHint = string.Empty;

    [ObservableProperty]
    private bool _isEngineReady = true;

    [ObservableProperty]
    private bool _blockImages;

    [ObservableProperty]
    private bool _blockMedia;

    [ObservableProperty]
    private bool _blockFonts;

    [ObservableProperty]
    private bool _disableGpu;

    [ObservableProperty]
    private string _blockedUrlPatternsText = string.Empty;

    [ObservableProperty]
    private FilterOption<ProcessCpuPriority> _selectedCpuPriorityOption;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MaxMemoryMbError))]
    [NotifyPropertyChangedFor(nameof(HasMaxMemoryMbError))]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    private int _maxMemoryMb;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RamModeDescription))]
    private FilterOption<RamOptimizationMode> _selectedRamOptimizationModeOption;

    [ObservableProperty]
    private bool _autoPurgeEnabled = true;

    [ObservableProperty]
    private int _autoPurgeIntervalSeconds = 90;

    public string RamModeDescription => SelectedRamOptimizationModeOption.Value switch
    {
        RamOptimizationMode.Standard => "Không giới hạn tiến trình renderer hay cache (tốn RAM nhất, mượt tối đa).",
        RamOptimizationMode.UltraLowRam => "Siêu tiết kiệm (~250–400 MB/profile): tối đa 1 renderer, cache 20 MB, tắt extension nếu không gắn.",
        _ => "Cân bằng (~350–550 MB/profile): tối đa 2 renderer, Memory Saver, V8 heap 384 MB, cache 32 MB.",
    };

    partial void OnSelectedRamOptimizationModeOptionChanged(FilterOption<RamOptimizationMode> value)
    {
        if (_suppressEngineSideEffects || value is null)
        {
            return;
        }

        var defaultInterval = ResourceLimitConfig.GetDefaultAutoPurgeIntervalSeconds(value.Value);
        AutoPurgeIntervalSeconds = defaultInterval;
        AutoPurgeEnabled = defaultInterval > 0;
    }

    public int NameLength => (Name ?? string.Empty).Length;
    public string NameCounterText => $"{NameLength}/{MaxNameLength}";

    public string NameError => InputValidationHelper.ValidateProfileName(Name, MaxNameLength);
    public bool HasNameError => !string.IsNullOrEmpty(NameError);

    public string StartupUrlsError => InputValidationHelper.ValidateStartupUrls(StartupUrlsText);
    public bool HasStartupUrlsError => !string.IsNullOrEmpty(StartupUrlsError);

    public string QuickProxyHostError => NetworkMode == ProfileNetworkMode.Proxy && ProxyMode == ProxyInputMode.QuickManual
        ? InputValidationHelper.ValidateProxyHost(QuickProxyHost)
        : string.Empty;
    public bool HasQuickProxyHostError => !string.IsNullOrEmpty(QuickProxyHostError);

    public string QuickProxyPortError => NetworkMode == ProfileNetworkMode.Proxy && ProxyMode == ProxyInputMode.QuickManual
        ? InputValidationHelper.ValidateProxyPort(QuickProxyPortText, out _)
        : string.Empty;
    public bool HasQuickProxyPortError => !string.IsNullOrEmpty(QuickProxyPortError);

    public string MaxMemoryMbError => InputValidationHelper.ValidateNonNegativeInt(MaxMemoryMb, "Giới hạn RAM (MB)");
    public bool HasMaxMemoryMbError => !string.IsNullOrEmpty(MaxMemoryMbError);

    public bool CanSave =>
        !IsSaving &&
        !HasNameError &&
        !HasStartupUrlsError &&
        !HasQuickProxyHostError &&
        !HasQuickProxyPortError &&
        !HasMaxMemoryMbError;

    public bool IsBasicActive => ActiveSection == DrawerSection.Basic;
    public bool IsCookieActive => ActiveSection == DrawerSection.Cookie;
    public bool IsProxyActive => ActiveSection == DrawerSection.Proxy;
    public bool IsPreferenceActive => ActiveSection == DrawerSection.Preference;
    public bool IsFingerprintActive => ActiveSection == DrawerSection.Fingerprint;

    public bool IsProxyDirect
    {
        get => ProxyMode == ProxyInputMode.Direct;
        set { if (value) ProxyMode = ProxyInputMode.Direct; }
    }

    public bool IsProxyFromPool
    {
        get => ProxyMode == ProxyInputMode.FromPool;
        set { if (value) ProxyMode = ProxyInputMode.FromPool; }
    }

    public bool IsProxyQuickManual
    {
        get => ProxyMode == ProxyInputMode.QuickManual;
        set { if (value) ProxyMode = ProxyInputMode.QuickManual; }
    }

    public BrowserEngineType SelectedEngine => SelectedEngineOption.Value;
    public bool IsPortableCoreSelected => SelectedEngine == BrowserEngineType.PortableChromium;
    public bool IsBraveSelected => SelectedEngine == BrowserEngineType.Brave;
    public bool IsEnginePortable => SelectedEngine == BrowserEngineType.PortableChromium;
    public bool IsEngineChrome => SelectedEngine == BrowserEngineType.Chrome;
    public bool IsEngineEdge => SelectedEngine == BrowserEngineType.Edge;
    public bool IsEngineBrave => SelectedEngine == BrowserEngineType.Brave;
    public bool IsEngineCocCoc => SelectedEngine == BrowserEngineType.CocCoc;

    public bool IsOsWindows => SelectedOsOption.Value == FingerprintOs.Windows;
    public bool IsOsMacOs => SelectedOsOption.Value == FingerprintOs.MacOS;
    public bool IsOsLinux => SelectedOsOption.Value == FingerprintOs.Linux;

    public bool CanManageCookiesNow => Mode == ProfileEditorMode.Edit && EditingProfileId.HasValue;

    public bool ShowEditingUuid => Mode == ProfileEditorMode.Edit && EditingProfileId.HasValue;

    public string EditingUuidText => EditingProfileId?.ToString("D") ?? string.Empty;

    [ObservableProperty]
    private string _copyUuidFeedback = string.Empty;

    [RelayCommand]
    public async Task CopyEditingUuidAsync()
    {
        if (!ShowEditingUuid)
        {
            return;
        }

        var copied = false;
        if (_clipboardWriter is not null)
        {
            try
            {
                copied = await _clipboardWriter(EditingUuidText).ConfigureAwait(false);
            }
            catch
            {
                copied = false;
            }
        }

        _dispatchToUi(() => CopyUuidFeedback = copied
            ? "Đã sao chép UUID."
            : $"Không sao chép tự động được. UUID: {EditingUuidText}");
    }

    // Segmented Noise/Real: Real maps to noise value 0; Noise restores the last
    // positive seed so toggling never loses the profile's existing value.
    public bool IsCanvasNoise => ParseNoiseValue(CanvasNoiseText) > 0.0;
    public bool IsCanvasReal => !IsCanvasNoise;
    public bool IsAudioNoise => ParseNoiseValue(AudioNoiseText) > 0.0;
    public bool IsAudioReal => !IsAudioNoise;
    public bool IsClientRectsNoise => ParseNoiseValue(ClientRectsNoiseText) > 0.0;
    public bool IsClientRectsReal => !IsClientRectsNoise;

    [RelayCommand]
    public void SetCanvasNoiseMode(bool noise) =>
        CanvasNoiseText = noise ? FormatNoise(EnsureNoiseSeed(ref _canvasNoiseSeed)) : "0";

    [RelayCommand]
    public void SetAudioNoiseMode(bool noise) =>
        AudioNoiseText = noise ? FormatNoise(EnsureNoiseSeed(ref _audioNoiseSeed)) : "0";

    [RelayCommand]
    public void SetClientRectsNoiseMode(bool noise) =>
        ClientRectsNoiseText = noise ? FormatNoise(EnsureNoiseSeed(ref _clientRectsNoiseSeed)) : "0";

    partial void OnCanvasNoiseTextChanged(string value) => RememberNoiseSeed(value, ref _canvasNoiseSeed);

    partial void OnAudioNoiseTextChanged(string value) => RememberNoiseSeed(value, ref _audioNoiseSeed);

    partial void OnClientRectsNoiseTextChanged(string value) => RememberNoiseSeed(value, ref _clientRectsNoiseSeed);

    private static double ParseNoiseValue(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) &&
        double.IsFinite(value)
            ? value
            : 0.0;

    private static void RememberNoiseSeed(string? text, ref double seed)
    {
        var value = ParseNoiseValue(text);
        if (value > 0.0 && value < 1.0)
        {
            seed = value;
        }
    }

    private static double EnsureNoiseSeed(ref double seed)
    {
        if (seed <= 0.0 || seed >= 1.0 || !double.IsFinite(seed))
        {
            seed = Math.Clamp(Random.Shared.NextDouble(), 0.000001, 0.999999);
        }

        return seed;
    }

    private static string FormatNoise(double value) =>
        value.ToString("0.######", CultureInfo.InvariantCulture);

    public IReadOnlyList<string> FingerprintSummaryChips
    {
        get
        {
            var chips = new List<string>
            {
                SelectedEngineOption.Label,
                SelectedOsOption.Label,
            };

            if (_currentFingerprint is { } fp)
            {
                chips.Add($"{fp.Screen.Width}×{fp.Screen.Height}");
            }

            if (!TimezoneLocaleHelper.IsAutoOrEmpty(Timezone))
            {
                chips.Add(Timezone.Trim());
            }
            else
            {
                chips.Add("Timezone: Auto");
            }

            if (!TimezoneLocaleHelper.IsAutoOrEmpty(Locale))
            {
                chips.Add(Locale.Trim());
            }

            chips.Add($"WebRTC: {SelectedWebRtcOption.Label}");
            chips.Add(IsCanvasNoise ? "Canvas: Noise" : "Canvas: Real");
            chips.Add(IsClientRectsNoise ? "ClientRects: Noise" : "ClientRects: Real");
            chips.Add(IsAudioNoise ? "Audio: Noise" : "Audio: Real");
            chips.Add($"CPU {HardwareConcurrency} · RAM {DeviceMemoryGb} GB");
            return chips;
        }
    }
    public bool HasNoTags => TagOptions.Count == 0;
    public bool HasNoExtensions => ExtensionOptions.Count == 0;

    [RelayCommand]
    public void SelectSection(DrawerSection section)
    {
        ActiveSection = section;
        SectionRequested?.Invoke(this, section);
    }

    [RelayCommand]
    public void SelectEngine(BrowserEngineType engineType)
    {
        var match = EngineOptions.FirstOrDefault(o => o.Value == engineType);
        if (match is not null)
        {
            SelectedEngineOption = match;
        }
    }

    [RelayCommand]
    public void SelectOs(FingerprintOs os)
    {
        var match = OsOptions.FirstOrDefault(o => o.Value == os);
        if (match is not null)
        {
            SelectedOsOption = match;
            GenerateRandomFingerprint(keepSeed: true);
        }
    }

    [RelayCommand]
    public void ClearCookieText()
    {
        CookieContentText = string.Empty;
        CookieStatusMessage = "Đã xóa nội dung Cookie trong khung nhập.";
    }

    public void ApplyPastedCookies(string? clipboardText)
    {
        if (string.IsNullOrWhiteSpace(clipboardText))
        {
            CookieStatusMessage = "Clipboard hiện đang trống.";
            return;
        }

        CookieContentText = clipboardText.Trim();
        var format = DetectCookieFormat(CookieContentText);
        CookieStatusMessage = $"Đã dán Cookie ({(format == CookieFormat.Json ? "JSON" : "Netscape")}). Sẽ nhập khi bấm Xác nhận.";
    }

    [RelayCommand]
    public void NormalizeStartupUrls()
    {
        var lines = StartupUrlsHelper.ParseLines(StartupUrlsText);
        var errors = StartupUrlsHelper.Validate(lines);
        StartupUrlsText = StartupUrlsHelper.ToMultilineText(lines);
        StartupUrl = StartupUrlsHelper.GetPrimaryUrl(lines) ?? string.Empty;

        StartupUrlsHint = errors.Count > 0
            ? string.Join(" ", errors)
            : lines.Count == 0
                ? "Chưa có URL mở sẵn."
                : $"Đã chuẩn hóa {lines.Count} URL mở sẵn hợp lệ.";
    }

    partial void OnSelectedEngineOptionChanged(FilterOption<BrowserEngineType> value)
    {
        if (_suppressEngineSideEffects)
        {
            return;
        }

        RebuildPortableCoreOptions(preferredCoreId: null);
        GenerateRandomFingerprint(keepSeed: true);
        _ = RefreshEngineReadinessHintAsync();
    }

    partial void OnSelectedProxyOptionChanged(FilterOption<Guid?>? value)
    {
        if (_suppressEngineSideEffects)
        {
            return;
        }

        if (value?.Value is Guid proxyId)
        {
            if (ProxyMode == ProxyInputMode.Direct)
            {
                ProxyMode = ProxyInputMode.FromPool;
            }

            ApplyProxyGeoIpIfAuto(proxyId);
        }
    }

    partial void OnNetworkModeChanged(ProfileNetworkMode value)
    {
        if (_suppressEngineSideEffects)
        {
            return;
        }

        _suppressEngineSideEffects = true;
        try
        {
            if (value == ProfileNetworkMode.Direct)
            {
                ProxyMode = ProxyInputMode.Direct;
                ClearAutoFilledProxyGeoIp();
            }
            else if (value == ProfileNetworkMode.Proxy)
            {
                if (ProxyMode == ProxyInputMode.Direct)
                {
                    ProxyMode = ProxyInputMode.FromPool;
                }

                if (SelectedProxyOption?.Value is Guid proxyId)
                {
                    ApplyProxyGeoIpIfAuto(proxyId);
                }
            }
            else if (value == ProfileNetworkMode.Vpn)
            {
                VpnCheckMessage = string.Empty;
                if (SelectedVpnOption?.Value is Guid vpnId)
                {
                    ApplyVpnGeoIpIfAuto(vpnId);
                }
            }
        }
        finally
        {
            _suppressEngineSideEffects = false;
        }
    }

    partial void OnSelectedVpnOptionChanged(FilterOption<Guid?>? value)
    {
        if (_suppressEngineSideEffects)
        {
            return;
        }

        if (value?.Value is Guid vpnId)
        {
            ApplyVpnGeoIpIfAuto(vpnId);
        }
    }

    [RelayCommand]
    public async Task CheckSelectedVpnAsync()
    {
        if (_vpnChecker is null)
        {
            VpnCheckMessage = "Dịch vụ kiểm tra VPN chưa được cấu hình.";
            return;
        }

        if (SelectedVpnOption?.Value is not Guid vpnId)
        {
            VpnCheckMessage = "Hãy chọn một cấu hình VPN trước khi kiểm tra.";
            return;
        }

        _dispatchToUi(() =>
        {
            IsCheckingVpn = true;
            VpnCheckMessage = "Đang bật tunnel tạm để kiểm tra VPN...";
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
                    ApplyVpnGeoIpIfAuto(vpnId);
                    VpnCheckMessage = $"Kết nối Live: {result.ExitIp ?? "—"} ({result.CountryCode ?? "N/A"}, {result.LatencyMs ?? 0} ms).";
                }
                else
                {
                    VpnCheckMessage = $"Không thể kết nối VPN: {result.ErrorMessage ?? "không phản hồi"}.";
                }
            });
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => VpnCheckMessage = $"Lỗi kiểm tra VPN: {ex.Message}");
        }
        finally
        {
            _dispatchToUi(() => IsCheckingVpn = false);
        }
    }

    [RelayCommand]
    public async Task AutoConfigureVpnOneClickAsync()
    {
        if (_vpnAutoConfigurator is null)
        {
            VpnCheckMessage = "Dịch vụ Tự cấu hình VPN 1 chạm chưa được cấu hình.";
            return;
        }

        _dispatchToUi(() =>
        {
            NetworkMode = ProfileNetworkMode.Vpn;
            IsCheckingVpn = true;
            VpnCheckMessage = "Đang tự tìm VPN Live hoặc tạo mới qua Cloudflare WARP...";
        });

        try
        {
            var result = await _vpnAutoConfigurator
                .AutoConfigureForProfileAsync(preferExistingLive: true, runLiveCheck: true)
                .ConfigureAwait(false);
            if (!result.Success || result.VpnProfile is null)
            {
                _dispatchToUi(() => VpnCheckMessage = result.ErrorMessage ?? "Tự cấu hình VPN 1 chạm thất bại.");
                return;
            }

            if (result.CreatedNew)
            {
                _vpnChangedDuringEdit = true;
            }

            if (_vpnProfileRepository is not null)
            {
                var updated = await _vpnProfileRepository.GetAllAsync().ConfigureAwait(false);
                _dispatchToUi(() =>
                {
                    _allVpns = updated.ToList();
                    RebuildVpnOptions(result.VpnProfile.Id);
                    ApplyVpnGeoIpIfAuto(result.VpnProfile.Id);
                    VpnCheckMessage = result.SourceSummary;
                });
            }
            else
            {
                _dispatchToUi(() => VpnCheckMessage = result.SourceSummary);
            }

            if (result.CreatedNew)
            {
                await NotifyVpnVaultChangedAsync().ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => VpnCheckMessage = $"Lỗi tự cấu hình VPN: {ex.Message}");
        }
        finally
        {
            _dispatchToUi(() => IsCheckingVpn = false);
        }
    }

    [RelayCommand]
    public async Task CreateDedicatedWarpVpnAsync()
    {
        if (_warpProvisioner is null)
        {
            _dispatchToUi(() => VpnCheckMessage = "Dịch vụ tạo nhanh Cloudflare WARP chưa được cấu hình.");
            return;
        }

        if (IsCheckingVpn || IsCreatingDedicatedWarp || IsCreatingInlineVpn)
        {
            return;
        }

        var suggestedName = BuildSuggestedVpnName("WARP");
        _dispatchToUi(() =>
        {
            NetworkMode = ProfileNetworkMode.Vpn;
            IsCreatingDedicatedWarp = true;
            VpnCheckMessage = "Đang sinh khóa X25519 và tạo cấu hình Cloudflare WARP mới...";
        });

        try
        {
            var result = await _warpProvisioner.ProvisionAsync(name: suggestedName).ConfigureAwait(false);
            if (!result.Success || result.VpnProfile is null)
            {
                _dispatchToUi(() => VpnCheckMessage = result.ErrorMessage ?? "Tạo cấu hình Cloudflare WARP mới thất bại.");
                return;
            }

            _vpnChangedDuringEdit = true;
            await ReloadVpnsAndSelectAsync(result.VpnProfile).ConfigureAwait(false);
            _dispatchToUi(() =>
            {
                ApplyVpnGeoIpIfAuto(result.VpnProfile.Id);
                VpnCheckMessage = $"Đã tạo & gắn '{result.VpnProfile.Name}' ({result.VpnProfile.ServerAddress}:{result.VpnProfile.ServerPort}).";
            });
            await NotifyVpnVaultChangedAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => VpnCheckMessage = $"Lỗi tạo Cloudflare WARP mới: {ex.Message}");
        }
        finally
        {
            _dispatchToUi(() => IsCreatingDedicatedWarp = false);
        }
    }

    [RelayCommand]
    public void ToggleInlineVpnCreator()
    {
        var opening = !IsInlineVpnCreatorOpen;
        if (opening)
        {
            NetworkMode = ProfileNetworkMode.Vpn;
            InlineVpnErrorMessage = string.Empty;
            InlineVpnStatusMessage = string.Empty;
        }

        IsInlineVpnCreatorOpen = opening;
    }

    [RelayCommand]
    public void CancelInlineVpnCreator()
    {
        IsInlineVpnCreatorOpen = false;
        InlineVpnErrorMessage = string.Empty;
        InlineVpnStatusMessage = string.Empty;
    }

    [RelayCommand]
    public void InsertInlineVpnTemplate()
    {
        if (SelectedInlineVpnTemplate?.Value is not VpnConfigTemplate template)
        {
            return;
        }

        InlineVpnRawConfig = template.Content;
        if (string.IsNullOrWhiteSpace(InlineVpnName))
        {
            InlineVpnName = template.Name.Replace(" mẫu", string.Empty, StringComparison.OrdinalIgnoreCase);
        }

        InlineVpnErrorMessage = string.Empty;
        InlineVpnStatusMessage = $"Đã chèn mẫu '{template.Name}'. Thay thông tin máy chủ/khóa thật rồi bấm Tạo & gắn vào Profile.";
    }

    public async Task ImportInlineVpnConfFileAsync(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        try
        {
            var content = await File.ReadAllTextAsync(filePath).ConfigureAwait(false);
            var fileBaseName = Path.GetFileNameWithoutExtension(filePath);
            var fileName = Path.GetFileName(filePath);
            _dispatchToUi(() =>
            {
                NetworkMode = ProfileNetworkMode.Vpn;
                IsInlineVpnCreatorOpen = true;
                InlineVpnRawConfig = content;
                if (string.IsNullOrWhiteSpace(InlineVpnName) && !string.IsNullOrWhiteSpace(fileBaseName))
                {
                    InlineVpnName = fileBaseName;
                }

                InlineVpnErrorMessage = string.Empty;
                InlineVpnStatusMessage = $"Đã nạp nội dung từ '{fileName}'. Bấm Tạo & gắn vào Profile để hoàn tất.";
            });
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => InlineVpnErrorMessage = $"Không đọc được file cấu hình: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task CreateInlineVpnAsync()
    {
        if (_vpnProfileRepository is null)
        {
            _dispatchToUi(() => InlineVpnErrorMessage = "Kho VPN chưa được cấu hình.");
            return;
        }

        if (IsCheckingVpn || IsCreatingDedicatedWarp || IsCreatingInlineVpn)
        {
            return;
        }

        var rawInput = InlineVpnRawConfig;
        if (string.IsNullOrWhiteSpace(rawInput))
        {
            _dispatchToUi(() => InlineVpnErrorMessage = "Vui lòng chọn file .conf hoặc dán cấu hình WireGuard / liên kết vless://, vmess://, trojan://, ss://.");
            return;
        }

        var explicitName = string.IsNullOrWhiteSpace(InlineVpnName) ? null : InlineVpnName.Trim();
        var single = _vpnConfigParser.ParseSingle(rawInput, explicitName);
        ParsedVpnConfig? chosenConfig = null;
        var extraNote = string.Empty;

        if (single.Success && single.Config is not null)
        {
            chosenConfig = single.Config;
        }
        else
        {
            var bulk = _vpnConfigParser.ParseBulk(rawInput, explicitName);
            if (bulk.ValidConfigs.Count == 0)
            {
                var errMsg = bulk.Errors.Count > 0
                    ? $"Cấu hình VPN không hợp lệ (dòng {bulk.Errors[0].LineNumber}): {bulk.Errors[0].Reason}"
                    : single.ErrorMessage ?? "Cấu hình VPN không hợp lệ.";
                _dispatchToUi(() =>
                {
                    InlineVpnErrorMessage = errMsg;
                    InlineVpnStatusMessage = string.Empty;
                });
                return;
            }

            chosenConfig = bulk.ValidConfigs[0];
            var skippedValid = bulk.ValidConfigs.Count - 1;
            var errorCount = bulk.Errors.Count;
            if (skippedValid > 0 || errorCount > 0)
            {
                extraNote = $" (chỉ lấy cấu hình hợp lệ đầu tiên; bỏ qua {skippedValid} mục dư và {errorCount} dòng lỗi)";
            }
        }

        var finalName = explicitName
            ?? (!string.IsNullOrWhiteSpace(chosenConfig.Name) ? chosenConfig.Name : BuildSuggestedVpnName("VPN"));
        var entity = VpnConfigParser.ToVpnProfile(chosenConfig, finalName, "Tạo nhanh từ ngăn kéo Profile");

        _dispatchToUi(() =>
        {
            IsCreatingInlineVpn = true;
            InlineVpnErrorMessage = string.Empty;
            InlineVpnStatusMessage = "Đang lưu cấu hình VPN mã hóa vào Kho VPN...";
        });

        try
        {
            await _vpnProfileRepository.CreateAsync(entity).ConfigureAwait(false);
            _vpnChangedDuringEdit = true;
            await ReloadVpnsAndSelectAsync(entity).ConfigureAwait(false);

            string summary;
            if (InlineVpnCheckLiveAfterCreate && _vpnChecker is not null)
            {
                _dispatchToUi(() => VpnCheckMessage = $"Đã tạo '{entity.Name}'. Đang kiểm tra kết nối Live...");
                var checkResult = await _vpnChecker.CheckVpnAsync(entity.Id).ConfigureAwait(false);
                await ReloadVpnsAndSelectAsync(entity).ConfigureAwait(false);
                summary = checkResult.IsOnline
                    ? $"Đã tạo & gắn '{entity.Name}' • Live: {checkResult.ExitIp ?? "—"} ({checkResult.CountryCode ?? "N/A"}, {checkResult.LatencyMs ?? 0} ms){extraNote}."
                    : $"Đã tạo & gắn '{entity.Name}' (chưa kết nối được: {checkResult.ErrorMessage ?? "không phản hồi"}){extraNote}.";
            }
            else
            {
                summary = $"Đã tạo & gắn '{entity.Name}' ({entity.ServerAddress}:{entity.ServerPort}){extraNote}.";
            }

            _dispatchToUi(() =>
            {
                NetworkMode = ProfileNetworkMode.Vpn;
                ApplyVpnGeoIpIfAuto(entity.Id);
                VpnCheckMessage = summary;
                InlineVpnName = string.Empty;
                InlineVpnRawConfig = string.Empty;
                InlineVpnErrorMessage = string.Empty;
                InlineVpnStatusMessage = string.Empty;
                IsInlineVpnCreatorOpen = false;
            });

            await NotifyVpnVaultChangedAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _dispatchToUi(() =>
            {
                InlineVpnErrorMessage = $"Không thể tạo cấu hình VPN: {ex.Message}";
                InlineVpnStatusMessage = string.Empty;
            });
        }
        finally
        {
            _dispatchToUi(() => IsCreatingInlineVpn = false);
        }
    }

    private string? BuildSuggestedVpnName(string prefix)
    {
        var trimmedProfileName = Name?.Trim();
        if (string.IsNullOrWhiteSpace(trimmedProfileName))
        {
            return null;
        }

        var combined = $"{prefix} - {trimmedProfileName}";
        return combined.Length > MaxNameLength ? combined[..MaxNameLength] : combined;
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
            // Keep inline VPN creation resilient if external UI refresh fails.
        }
    }

    [RelayCommand]
    public void OpenVpnVault()
    {
        IsOpen = false;
        _navigateToVpnVaultAction?.Invoke();
    }

    private void ApplyVpnGeoIpIfAuto(Guid vpnId)
    {
        var vpn = _allVpns.FirstOrDefault(v => v.Id == vpnId);
        if (vpn is null)
        {
            return;
        }

        var vpnTimezone = TimezoneLocaleHelper.FirstNonEmptyNonAuto(vpn.Timezone);
        if (vpnTimezone is not null &&
            (TimezoneLocaleHelper.IsAutoOrEmpty(Timezone) ||
             string.Equals(Timezone.Trim(), _timezoneAutoFilledFromProxy, StringComparison.OrdinalIgnoreCase)))
        {
            Timezone = vpnTimezone;
            _timezoneAutoFilledFromProxy = vpnTimezone;
        }

        var vpnLocale = TimezoneLocaleHelper.FirstNonEmptyNonAuto(
            vpn.Locale,
            CountryToLocaleMapper.Resolve(vpn.CountryCode));
        if (vpnLocale is not null &&
            (TimezoneLocaleHelper.IsAutoOrEmpty(Locale) ||
             string.Equals(Locale.Trim(), _localeAutoFilledFromProxy, StringComparison.OrdinalIgnoreCase)))
        {
            Locale = vpnLocale;
            _localeAutoFilledFromProxy = vpnLocale;
        }
    }

    partial void OnProxyModeChanged(ProxyInputMode value)
    {
        if (_suppressEngineSideEffects)
        {
            return;
        }

        if (value == ProxyInputMode.Direct)
        {
            if (NetworkMode == ProfileNetworkMode.Proxy)
            {
                NetworkMode = ProfileNetworkMode.Direct;
            }

            ClearAutoFilledProxyGeoIp();
        }
        else if (value is ProxyInputMode.FromPool or ProxyInputMode.QuickManual)
        {
            NetworkMode = ProfileNetworkMode.Proxy;
            if (value == ProxyInputMode.FromPool && SelectedProxyOption?.Value is Guid proxyId)
            {
                ApplyProxyGeoIpIfAuto(proxyId);
            }
        }
    }

    private void ApplyProxyGeoIpIfAuto(Guid proxyId)
    {
        var proxy = _allProxies.FirstOrDefault(p => p.Id == proxyId);
        if (proxy is null || proxy.ProxyType == ProxyType.Direct)
        {
            return;
        }

        var proxyTimezone = TimezoneLocaleHelper.FirstNonEmptyNonAuto(proxy.Timezone);
        if (proxyTimezone is not null &&
            (TimezoneLocaleHelper.IsAutoOrEmpty(Timezone) ||
             string.Equals(Timezone.Trim(), _timezoneAutoFilledFromProxy, StringComparison.OrdinalIgnoreCase)))
        {
            Timezone = proxyTimezone;
            _timezoneAutoFilledFromProxy = proxyTimezone;
        }

        var proxyLocale = TimezoneLocaleHelper.FirstNonEmptyNonAuto(
            proxy.Locale,
            CountryToLocaleMapper.Resolve(proxy.CountryCode));
        if (proxyLocale is not null &&
            (TimezoneLocaleHelper.IsAutoOrEmpty(Locale) ||
             string.Equals(Locale.Trim(), _localeAutoFilledFromProxy, StringComparison.OrdinalIgnoreCase)))
        {
            Locale = proxyLocale;
            _localeAutoFilledFromProxy = proxyLocale;
        }
    }

    private void ClearAutoFilledProxyGeoIp()
    {
        if (_timezoneAutoFilledFromProxy is not null &&
            string.Equals(Timezone.Trim(), _timezoneAutoFilledFromProxy, StringComparison.OrdinalIgnoreCase))
        {
            Timezone = string.Empty;
        }

        if (_localeAutoFilledFromProxy is not null &&
            string.Equals(Locale.Trim(), _localeAutoFilledFromProxy, StringComparison.OrdinalIgnoreCase))
        {
            Locale = string.Empty;
        }

        _timezoneAutoFilledFromProxy = null;
        _localeAutoFilledFromProxy = null;
    }

    partial void OnStartupUrlsTextChanged(string value)
    {
        var lines = StartupUrlsHelper.ParseLines(value);
        StartupUrl = StartupUrlsHelper.GetPrimaryUrl(lines) ?? string.Empty;
    }

    private async Task RefreshEngineReadinessHintAsync()
    {
        if (_browserDependencyService is null)
        {
            return;
        }

        try
        {
            var status = await _browserDependencyService
                .IsEngineReadyAsync(SelectedEngine, SelectedPortableCoreOption?.Value)
                .ConfigureAwait(false);
            _dispatchToUi(() =>
            {
                IsEngineReady = status.IsReady;
                EngineReadinessHint = status.Message;
            });
        }
        catch
        {
            // Non-fatal UI hint.
        }
    }

    public async Task OpenForCreateAsync(CancellationToken cancellationToken = default)
    {
        await LoadCatalogsAsync(cancellationToken).ConfigureAwait(false);
        _dispatchToUi(() =>
        {
            _suppressEngineSideEffects = true;
            try
            {
                Mode = ProfileEditorMode.Create;
                Title = "Tạo hồ sơ mới";
                ActiveSection = DrawerSection.Basic;
                EditingProfileId = null;
                SourceProfileId = null;
                CopyUuidFeedback = string.Empty;
                Name = Guid.NewGuid().ToString();
                SelectedEngineOption = EngineOptions.First(o => o.Value == BrowserEngineType.Chrome);
                SelectedOsOption = OsOptions.FirstOrDefault(o => o.Value == AutoProfileEngineSelector.SelectHostFriendlyOs()) ?? OsOptions[0];
                Timezone = string.Empty;
                Locale = string.Empty;
                _timezoneAutoFilledFromProxy = null;
                _localeAutoFilledFromProxy = null;
                SelectedGroupOption = GroupOptions.FirstOrDefault();
                SelectedProxyOption = ProxyOptions.FirstOrDefault();
                SelectedVpnOption = VpnOptions.FirstOrDefault();
                NetworkMode = ProfileNetworkMode.Direct;
                ProxyMode = ProxyInputMode.Direct;
                VpnCheckMessage = string.Empty;
                ResetInlineVpnCreatorState();
                _vpnChangedDuringEdit = false;
                SelectedQuickProxyTypeOption = QuickProxyTypeOptions[0];
                QuickProxyHost = string.Empty;
                QuickProxyPortText = string.Empty;
                QuickProxyUsername = string.Empty;
                QuickProxyPassword = string.Empty;
                SelectedWebRtcOption = WebRtcPolicyOptions[0];
                DisableBraveShieldsAndRewards = true;
                StartupUrl = string.Empty;
                StartupUrlsText = string.Empty;
                StartupUrlsHint = string.Empty;
                Notes = string.Empty;
                CookieContentText = string.Empty;
                CookieFilePath = string.Empty;
                CookieStatusMessage = string.Empty;
                ValidationError = string.Empty;
                AutoConfigMessage = string.Empty;
                IsAdvancedExpanded = false;
                IsMoreLoadingSettingsExpanded = false;
                CloudSyncOptIn = false;
                ApplyResourceLimitsToFields(new ResourceLimitConfig());
                RebuildPortableCoreOptions(null);
            }
            finally
            {
                _suppressEngineSideEffects = false;
            }

            OnPropertyChanged(nameof(CanManageCookiesNow));
            OnPropertyChanged(nameof(HasNoTags));
            OnPropertyChanged(nameof(HasNoExtensions));
            GenerateRandomFingerprint(keepSeed: false);
            _ = RefreshEngineReadinessHintAsync();
            IsOpen = true;
        });
    }

    public async Task OpenForEditAsync(Guid profileId, CancellationToken cancellationToken = default)
    {
        var profile = await _profileRepository.GetByIdAsync(profileId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Profile '{profileId}' not found.");
        var tagIds = await _profileRepository.GetTagIdsAsync(profileId, cancellationToken).ConfigureAwait(false);
        var bravePref = await _settingsRepository.GetAsync(GetBraveShieldsSettingKey(profileId), cancellationToken).ConfigureAwait(false);
        var cloudPref = await _settingsRepository.GetAsync(GetCloudOptInSettingKey(profileId), cancellationToken).ConfigureAwait(false);
        await LoadCatalogsAsync(cancellationToken).ConfigureAwait(false);

        _dispatchToUi(() =>
        {
            PopulateFromProfile(profile, tagIds, bravePref, cloudPref, ProfileEditorMode.Edit);
            OnPropertyChanged(nameof(CanManageCookiesNow));
            OnPropertyChanged(nameof(HasNoTags));
            OnPropertyChanged(nameof(HasNoExtensions));
            _ = RefreshEngineReadinessHintAsync();
            IsOpen = true;
        });
    }

    public async Task OpenForCloneAsync(Guid sourceProfileId, CancellationToken cancellationToken = default)
    {
        var profile = await _profileRepository.GetByIdAsync(sourceProfileId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Profile '{sourceProfileId}' not found.");
        var tagIds = await _profileRepository.GetTagIdsAsync(sourceProfileId, cancellationToken).ConfigureAwait(false);
        var bravePref = await _settingsRepository.GetAsync(GetBraveShieldsSettingKey(sourceProfileId), cancellationToken).ConfigureAwait(false);
        var cloudPref = await _settingsRepository.GetAsync(GetCloudOptInSettingKey(sourceProfileId), cancellationToken).ConfigureAwait(false);
        await LoadCatalogsAsync(cancellationToken).ConfigureAwait(false);

        _dispatchToUi(() =>
        {
            PopulateFromProfile(profile, tagIds, bravePref, cloudPref, ProfileEditorMode.Clone);
            var copyName = $"{profile.Name} (Bản sao)";
            Name = copyName.Length > MaxNameLength ? copyName[..MaxNameLength] : copyName;
            OnPropertyChanged(nameof(CanManageCookiesNow));
            OnPropertyChanged(nameof(HasNoTags));
            OnPropertyChanged(nameof(HasNoExtensions));
            _ = RefreshEngineReadinessHintAsync();
            IsOpen = true;
        });
    }

    [RelayCommand]
    public void RandomFingerprint()
    {
        if (string.IsNullOrWhiteSpace(Name))
        {
            Name = Guid.NewGuid().ToString();
        }

        GenerateRandomFingerprint(keepSeed: false);
    }

    [RelayCommand]
    public async Task AutoConfigureAllAsync()
    {
        ValidationError = string.Empty;
        if (_autoProfileConfigurator is null)
        {
            if (string.IsNullOrWhiteSpace(Name))
            {
                Name = $"Profile #{Random.Shared.Next(10, 99)}";
            }

            SelectedOsOption = OsOptions.FirstOrDefault(o => o.Value == AutoProfileEngineSelector.SelectHostFriendlyOs()) ?? OsOptions[0];
            GenerateRandomFingerprint(keepSeed: false);
            AutoConfigMessage = "Đã tự cấu hình ngẫu nhiên Fingerprint an toàn.";
            return;
        }

        try
        {
            var draft = await _autoProfileConfigurator.BuildDraftAsync(new AutoProfileRequest
            {
                GroupId = SelectedGroupOption?.Value,
                ProxyMode = AutoProfileProxyMode.BalancedLiveProxies,
            }).ConfigureAwait(false);

            var draftFp = FingerprintProfile.FromJson(draft.FingerprintJson);
            _dispatchToUi(() =>
            {
                _suppressEngineSideEffects = true;
                try
                {
                    if (string.IsNullOrWhiteSpace(Name) || Mode == ProfileEditorMode.Create)
                    {
                        Name = draft.Name;
                    }

                    SelectedEngineOption = EngineOptions.FirstOrDefault(e => e.Value == draft.BrowserEngine) ?? EngineOptions[0];
                    RebuildPortableCoreOptions(draft.BrowserCoreId);
                    SelectedOsOption = OsOptions.FirstOrDefault(o => o.Value == draftFp.TargetOs) ?? OsOptions[0];
                    if (draft.ProxyId.HasValue)
                    {
                        ProxyMode = ProxyInputMode.FromPool;
                        SelectedProxyOption = ProxyOptions.FirstOrDefault(p => p.Value == draft.ProxyId.Value) ?? ProxyOptions.FirstOrDefault();
                    }
                    else
                    {
                        ProxyMode = ProxyInputMode.Direct;
                    }

                    ApplyFingerprintToFields(draftFp);
                    ApplyResourceLimitsToFields(new ResourceLimitConfig());
                    DisableBraveShieldsAndRewards = true;
                    AutoConfigMessage = $"Đã tự cấu hình: {draft.BrowserEngine}, {draftFp.TargetOs}" +
                                        (draft.ProxyId.HasValue ? ", đã chọn Proxy Live ít dùng nhất." : ", Trực tiếp.");
                }
                finally
                {
                    _suppressEngineSideEffects = false;
                }
            });
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => ValidationError = $"Không thể tự cấu hình: {ex.Message}");
        }
    }

    [RelayCommand]
    public void Cancel()
    {
        var shouldNotifyVpnVault = _vpnChangedDuringEdit;
        _vpnChangedDuringEdit = false;
        IsOpen = false;
        ResetInlineVpnCreatorState();
        ValidationError = string.Empty;
        CookieStatusMessage = string.Empty;
        StartupUrlsHint = string.Empty;
        if (shouldNotifyVpnVault)
        {
            _ = NotifyVpnVaultChangedAsync();
        }
    }

    private void ResetInlineVpnCreatorState()
    {
        IsInlineVpnCreatorOpen = false;
        InlineVpnName = string.Empty;
        InlineVpnRawConfig = string.Empty;
        InlineVpnCheckLiveAfterCreate = false;
        InlineVpnStatusMessage = string.Empty;
        InlineVpnErrorMessage = string.Empty;
    }

    [RelayCommand]
    public async Task ImportCookiesAsync()
    {
        if (!CanManageCookiesNow)
        {
            CookieStatusMessage = "Hãy lưu hồ sơ trước khi nhập Cookie từ tệp.";
            return;
        }

        if (string.IsNullOrWhiteSpace(CookieFilePath))
        {
            CookieStatusMessage = "Nhập đường dẫn tệp Cookie cần nhập.";
            return;
        }

        try
        {
            var count = await _profileStorage.ImportCookiesAsync(
                EditingProfileId!.Value,
                SelectedEngine,
                CookieFilePath.Trim(),
                SelectedCookieFormatOption.Value).ConfigureAwait(false);
            _dispatchToUi(() => CookieStatusMessage = $"Đã nhập {count} cookie ({SelectedCookieFormatOption.Value}).");
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => CookieStatusMessage = $"Nhập Cookie thất bại: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task ExportCookiesAsync()
    {
        if (!CanManageCookiesNow)
        {
            CookieStatusMessage = "Hãy lưu hồ sơ trước khi xuất Cookie.";
            return;
        }

        if (string.IsNullOrWhiteSpace(CookieFilePath))
        {
            CookieStatusMessage = "Nhập đường dẫn tệp đích để xuất Cookie.";
            return;
        }

        try
        {
            var count = await _profileStorage.ExportCookiesAsync(
                EditingProfileId!.Value,
                SelectedEngine,
                CookieFilePath.Trim(),
                SelectedCookieFormatOption.Value).ConfigureAwait(false);
            _dispatchToUi(() => CookieStatusMessage = $"Đã xuất {count} cookie ({SelectedCookieFormatOption.Value}).");
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => CookieStatusMessage = $"Xuất Cookie thất bại: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task SaveAsync()
    {
        ValidationError = string.Empty;
        if (string.IsNullOrWhiteSpace(Name))
        {
            ValidationError = "Tên hồ sơ không được để trống.";
            ActiveSection = DrawerSection.Basic;
            return;
        }

        var trimmedName = Name.Trim();
        if (trimmedName.Length > MaxNameLength)
        {
            ValidationError = $"Tên hồ sơ tối đa {MaxNameLength} ký tự.";
            ActiveSection = DrawerSection.Basic;
            return;
        }

        var startupUrls = StartupUrlsHelper.ParseLines(StartupUrlsText);
        var urlErrors = StartupUrlsHelper.Validate(startupUrls);
        if (urlErrors.Count > 0)
        {
            ValidationError = string.Join(" ", urlErrors);
            StartupUrlsHint = ValidationError;
            ActiveSection = DrawerSection.Basic;
            return;
        }

        if (NetworkMode == ProfileNetworkMode.Proxy && ProxyMode == ProxyInputMode.QuickManual)
        {
            var proxyError = InputValidationHelper.ValidateProxyHostPort(QuickProxyHost, QuickProxyPortText, out _);
            if (!string.IsNullOrEmpty(proxyError))
            {
                ValidationError = proxyError;
                ActiveSection = DrawerSection.Proxy;
                return;
            }
        }

        if (NetworkMode == ProfileNetworkMode.Vpn && SelectedVpnOption?.Value is null)
        {
            ValidationError = "Vui lòng chọn một cấu hình VPN trong Kho VPN (hoặc chuyển sang Trực tiếp / Proxy).";
            ActiveSection = DrawerSection.Proxy;
            return;
        }

        if (!TryBuildValidatedFingerprint(out var fpJson, out var seed, out var fpError))
        {
            ValidationError = fpError!;
            ActiveSection = DrawerSection.Fingerprint;
            return;
        }

        if (MaxMemoryMb < 0)
        {
            ValidationError = "Giới hạn RAM (MB) không được âm (nhập 0 để không giới hạn).";
            ActiveSection = DrawerSection.Preference;
            return;
        }

        var resourceLimits = BuildResourceLimitsFromFields();
        var limitErrors = resourceLimits.Validate();
        if (limitErrors.Count > 0)
        {
            ValidationError = string.Join("; ", limitErrors);
            ActiveSection = DrawerSection.Preference;
            return;
        }

        var resourceLimitJson = resourceLimits.ToJson();
        var startupUrlsJson = StartupUrlsHelper.Serialize(startupUrls);
        var primaryStartupUrl = StartupUrlsHelper.GetPrimaryUrl(startupUrls);

        IsSaving = true;
        try
        {
            Guid? resolvedProxyId = null;
            Guid? resolvedVpnId = null;
            var resolvedNetworkMode = NetworkMode;

            if (NetworkMode == ProfileNetworkMode.Proxy)
            {
                resolvedProxyId = ProxyMode switch
                {
                    ProxyInputMode.Direct => null,
                    ProxyInputMode.FromPool => SelectedProxyOption?.Value,
                    ProxyInputMode.QuickManual => (await _proxyRepository.CreateAsync(new ProxyServer
                    {
                        Name = $"{QuickProxyHost.Trim()}:{QuickProxyPortText.Trim()}",
                        ProxyType = SelectedQuickProxyTypeOption.Value,
                        Host = QuickProxyHost.Trim(),
                        Port = int.Parse(QuickProxyPortText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture),
                        Username = NullIfWhiteSpace(QuickProxyUsername),
                        Password = NullIfWhiteSpace(QuickProxyPassword),
                        Status = ProxyStatus.Unknown,
                    }).ConfigureAwait(false)).Id,
                    _ => null,
                };
                resolvedNetworkMode = resolvedProxyId.HasValue ? ProfileNetworkMode.Proxy : ProfileNetworkMode.Direct;
            }
            else if (NetworkMode == ProfileNetworkMode.Vpn)
            {
                resolvedVpnId = SelectedVpnOption?.Value;
                resolvedNetworkMode = ProfileNetworkMode.Vpn;
            }
            else
            {
                resolvedNetworkMode = ProfileNetworkMode.Direct;
            }

            var selectedTagIds = TagOptions.Where(t => t.IsSelected).Select(t => t.Value).ToArray();
            var selectedExtIds = ExtensionOptions.Where(e => e.IsSelected).Select(e => e.Value).ToArray();
            var extJson = JsonSerializer.Serialize(selectedExtIds);
            var selectedCoreId = IsPortableCoreSelected ? SelectedPortableCoreOption?.Value : null;

            Guid savedProfileId;
            if (Mode == ProfileEditorMode.Edit && EditingProfileId.HasValue)
            {
                var profile = await _profileRepository.GetByIdAsync(EditingProfileId.Value).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("Hồ sơ không còn tồn tại.");

                var engineChanged = profile.BrowserEngine != SelectedEngine;
                profile.Name = trimmedName;
                profile.BrowserEngine = SelectedEngine;
                profile.BrowserCoreId = selectedCoreId;
                profile.GroupId = SelectedGroupOption?.Value;
                profile.NetworkMode = resolvedNetworkMode;
                profile.ProxyId = resolvedProxyId;
                profile.VpnProfileId = resolvedVpnId;
                profile.FingerprintSeed = seed;
                profile.FingerprintJson = fpJson;
                profile.ResourceLimitJson = resourceLimitJson;
                profile.ExtensionIdsJson = extJson;
                profile.StartupUrl = primaryStartupUrl;
                profile.StartupUrlsJson = startupUrlsJson;
                profile.Notes = NullIfWhiteSpace(Notes);

                if (engineChanged)
                {
                    profile.UserDataDir = await _profileStorage
                        .CreateUserDataDirectoryAsync(profile.Id, profile.BrowserEngine)
                        .ConfigureAwait(false);
                }

                await _profileRepository.UpdateAsync(profile).ConfigureAwait(false);
                await _profileRepository.SetTagsAsync(profile.Id, selectedTagIds).ConfigureAwait(false);
                savedProfileId = profile.Id;
            }
            else
            {
                savedProfileId = Guid.NewGuid();
                string userDataDir;
                if (Mode == ProfileEditorMode.Clone && SourceProfileId.HasValue)
                {
                    try
                    {
                        userDataDir = await _profileStorage.CloneUserDataDirectoryAsync(
                            SourceProfileId.Value,
                            _sourceEngine,
                            savedProfileId,
                            SelectedEngine,
                            overwrite: true).ConfigureAwait(false);
                    }
                    catch (DirectoryNotFoundException)
                    {
                        userDataDir = await _profileStorage
                            .CreateUserDataDirectoryAsync(savedProfileId, SelectedEngine)
                            .ConfigureAwait(false);
                    }
                }
                else
                {
                    userDataDir = await _profileStorage
                        .CreateUserDataDirectoryAsync(savedProfileId, SelectedEngine)
                        .ConfigureAwait(false);
                }

                var created = new Profile
                {
                    Id = savedProfileId,
                    Name = trimmedName,
                    BrowserEngine = SelectedEngine,
                    BrowserCoreId = selectedCoreId,
                    GroupId = SelectedGroupOption?.Value,
                    NetworkMode = resolvedNetworkMode,
                    ProxyId = resolvedProxyId,
                    VpnProfileId = resolvedVpnId,
                    UserDataDir = userDataDir,
                    FingerprintSeed = seed,
                    FingerprintJson = fpJson,
                    ResourceLimitJson = resourceLimitJson,
                    ExtensionIdsJson = extJson,
                    StartupUrl = primaryStartupUrl,
                    StartupUrlsJson = startupUrlsJson,
                    Notes = NullIfWhiteSpace(Notes),
                    Status = ProfileStatus.Stopped,
                };

                await _profileRepository.CreateAsync(created).ConfigureAwait(false);
                if (selectedTagIds.Length > 0)
                {
                    await _profileRepository.SetTagsAsync(created.Id, selectedTagIds).ConfigureAwait(false);
                }
            }

            if (IsBraveSelected)
            {
                await _settingsRepository.SetAsync(
                    GetBraveShieldsSettingKey(savedProfileId),
                    DisableBraveShieldsAndRewards ? "true" : "false").ConfigureAwait(false);
            }

            await _settingsRepository.SetAsync(
                GetCloudOptInSettingKey(savedProfileId),
                CloudSyncOptIn ? "true" : "false").ConfigureAwait(false);

            // Import pasted cookies if provided.
            if (!string.IsNullOrWhiteSpace(CookieContentText))
            {
                var cookieError = await ImportPastedCookiesAsync(savedProfileId, SelectedEngine, CookieContentText)
                    .ConfigureAwait(false);
                if (cookieError is not null)
                {
                    _dispatchToUi(() =>
                    {
                        CookieStatusMessage = cookieError;
                        ValidationError = cookieError;
                        ActiveSection = DrawerSection.Cookie;
                    });
                    return;
                }
            }

            _dispatchToUi(() => IsOpen = false);
            _vpnChangedDuringEdit = false;
            if (_onSaved is not null)
            {
                await _onSaved().ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => ValidationError = $"Lưu hồ sơ thất bại: {ex.Message}");
        }
        finally
        {
            _dispatchToUi(() => IsSaving = false);
        }
    }

    private async Task<string?> ImportPastedCookiesAsync(Guid profileId, BrowserEngineType engineType, string rawCookies)
    {
        var format = DetectCookieFormat(rawCookies);
        var ext = format == CookieFormat.Json ? ".json" : ".txt";
        var tempFile = Path.Combine(Path.GetTempPath(), $"mp-cookies-{Guid.NewGuid():N}{ext}");
        try
        {
            await File.WriteAllTextAsync(tempFile, rawCookies.Trim()).ConfigureAwait(false);
            await _profileStorage.ImportCookiesAsync(profileId, engineType, tempFile, format).ConfigureAwait(false);
            return null;
        }
        catch (Exception ex)
        {
            return $"Hồ sơ đã được lưu nhưng Cookie dán không hợp lệ: {ex.Message}";
        }
        finally
        {
            try
            {
                if (File.Exists(tempFile))
                {
                    File.Delete(tempFile);
                }
            }
            catch
            {
            }
        }
    }

    private static CookieFormat DetectCookieFormat(string content) =>
        ManagerProfile.Infrastructure.Storage.CookieSerializer.DetectFormat(content);

    private void PopulateFromProfile(
        Profile profile,
        IReadOnlyList<Guid> tagIds,
        string? bravePref,
        string? cloudPref,
        ProfileEditorMode mode)
    {
        _suppressEngineSideEffects = true;
        try
        {
            _timezoneAutoFilledFromProxy = null;
            _localeAutoFilledFromProxy = null;

            Mode = mode;
            Title = mode == ProfileEditorMode.Clone ? "Nhân bản hồ sơ" : "Chỉnh sửa hồ sơ";
            ActiveSection = DrawerSection.Basic;
            EditingProfileId = mode == ProfileEditorMode.Edit ? profile.Id : null;
            CopyUuidFeedback = string.Empty;
            SourceProfileId = mode == ProfileEditorMode.Clone ? profile.Id : null;
            _sourceEngine = profile.BrowserEngine;

            Name = profile.Name;
            SelectedEngineOption = EngineOptions.FirstOrDefault(o => o.Value == profile.BrowserEngine) ?? EngineOptions[0];
            RebuildPortableCoreOptions(profile.BrowserCoreId);
            SelectedGroupOption = GroupOptions.FirstOrDefault(g => g.Value == profile.GroupId) ?? GroupOptions[0];

            if (profile.NetworkMode == ProfileNetworkMode.Vpn && profile.VpnProfileId.HasValue)
            {
                NetworkMode = ProfileNetworkMode.Vpn;
                ProxyMode = ProxyInputMode.Direct;
                SelectedProxyOption = ProxyOptions.FirstOrDefault();
                SelectedVpnOption = VpnOptions.FirstOrDefault(v => v.Value == profile.VpnProfileId) ?? VpnOptions.FirstOrDefault();
            }
            else if (profile.NetworkMode == ProfileNetworkMode.Proxy || profile.ProxyId.HasValue)
            {
                NetworkMode = profile.ProxyId.HasValue ? ProfileNetworkMode.Proxy : ProfileNetworkMode.Direct;
                ProxyMode = profile.ProxyId.HasValue ? ProxyInputMode.FromPool : ProxyInputMode.Direct;
                SelectedProxyOption = ProxyOptions.FirstOrDefault(p => p.Value == profile.ProxyId) ?? ProxyOptions.FirstOrDefault();
                SelectedVpnOption = VpnOptions.FirstOrDefault();
            }
            else
            {
                NetworkMode = ProfileNetworkMode.Direct;
                ProxyMode = ProxyInputMode.Direct;
                SelectedProxyOption = ProxyOptions.FirstOrDefault();
                SelectedVpnOption = VpnOptions.FirstOrDefault();
            }
            VpnCheckMessage = string.Empty;
            ResetInlineVpnCreatorState();
            _vpnChangedDuringEdit = false;

            QuickProxyHost = string.Empty;
            QuickProxyPortText = string.Empty;
            QuickProxyUsername = string.Empty;
            QuickProxyPassword = string.Empty;

            var urls = StartupUrlsHelper.Parse(profile.StartupUrlsJson, profile.StartupUrl);
            StartupUrlsText = StartupUrlsHelper.ToMultilineText(urls);
            StartupUrl = StartupUrlsHelper.GetPrimaryUrl(urls) ?? string.Empty;
            StartupUrlsHint = string.Empty;
            Notes = profile.Notes ?? string.Empty;
            DisableBraveShieldsAndRewards = !string.Equals(bravePref, "false", StringComparison.OrdinalIgnoreCase);
            CloudSyncOptIn = string.Equals(cloudPref, "true", StringComparison.OrdinalIgnoreCase);

            var tagSet = tagIds.ToHashSet();
            foreach (var item in TagOptions)
            {
                item.IsSelected = tagSet.Contains(item.Value);
            }

            var extSet = ParseGuidList(profile.ExtensionIdsJson).ToHashSet();
            foreach (var item in ExtensionOptions)
            {
                item.IsSelected = extSet.Contains(item.Value);
            }

            CookieContentText = string.Empty;
            CookieFilePath = string.Empty;
            CookieStatusMessage = string.Empty;
            ValidationError = string.Empty;
            AutoConfigMessage = string.Empty;
            IsMoreLoadingSettingsExpanded = false;
            ApplyResourceLimitsToFields(ResourceLimitConfig.FromJson(profile.ResourceLimitJson));

            if (!string.IsNullOrWhiteSpace(profile.FingerprintJson) &&
                !string.Equals(profile.FingerprintJson.Trim(), "{}", StringComparison.Ordinal))
            {
                try
                {
                    ApplyFingerprintToFields(FingerprintProfile.FromJson(profile.FingerprintJson));
                }
                catch
                {
                    FingerprintSeed = profile.FingerprintSeed;
                    GenerateRandomFingerprint(keepSeed: !string.IsNullOrWhiteSpace(profile.FingerprintSeed));
                }
            }
            else
            {
                FingerprintSeed = profile.FingerprintSeed;
                GenerateRandomFingerprint(keepSeed: !string.IsNullOrWhiteSpace(profile.FingerprintSeed));
            }
        }
        finally
        {
            _suppressEngineSideEffects = false;
        }
    }

    private void GenerateRandomFingerprint(bool keepSeed)
    {
        var seed = keepSeed && !string.IsNullOrWhiteSpace(FingerprintSeed)
            ? FingerprintSeed.Trim()
            : Guid.NewGuid().ToString("N")[..16];

        var generated = _fingerprintGenerator.Generate(new FingerprintGenerationOptions(
            Seed: seed,
            TargetOs: SelectedOsOption.Value,
            EngineType: SelectedEngine,
            Timezone: NullIfWhiteSpace(Timezone),
            Locale: NullIfWhiteSpace(Locale),
            WebRtcPolicy: SelectedWebRtcOption.Value));

        ApplyFingerprintToFields(generated);
    }

    private void ApplyFingerprintToFields(FingerprintProfile fp)
    {
        _currentFingerprint = fp;
        FingerprintSeed = fp.Seed;
        SelectedOsOption = OsOptions.FirstOrDefault(o => o.Value == fp.TargetOs) ?? OsOptions[0];
        SelectedWebRtcOption = WebRtcPolicyOptions.FirstOrDefault(w => w.Value == fp.WebRtcPolicy) ?? WebRtcPolicyOptions[0];
        UserAgent = fp.UserAgent;
        WebGlVendor = fp.WebGl.UnmaskedVendor;
        WebGlRenderer = fp.WebGl.UnmaskedRenderer;
        CanvasNoiseText = fp.Noise.CanvasNoiseSeed.ToString("0.######", CultureInfo.InvariantCulture);
        AudioNoiseText = fp.Noise.AudioNoiseSeed.ToString("0.######", CultureInfo.InvariantCulture);
        ClientRectsNoiseText = fp.Noise.ClientRectsNoiseSeed.ToString("0.######", CultureInfo.InvariantCulture);
        HardwareConcurrency = fp.HardwareConcurrency;
        DeviceMemoryGb = fp.DeviceMemoryGb;
        Timezone = fp.Timezone;
        Locale = fp.Locale;
        OnPropertyChanged(nameof(FingerprintSummaryChips));
    }

    private bool TryBuildValidatedFingerprint(out string json, out string seed, out string? error)
    {
        json = "{}";
        seed = string.IsNullOrWhiteSpace(FingerprintSeed)
            ? Guid.NewGuid().ToString("N")[..16]
            : FingerprintSeed.Trim();
        error = null;

        var fp = _currentFingerprint is not null &&
                 _currentFingerprint.EngineType == SelectedEngine &&
                 _currentFingerprint.TargetOs == SelectedOsOption.Value
            ? FingerprintProfile.FromJson(_currentFingerprint.ToJson())
            : _fingerprintGenerator.Generate(new FingerprintGenerationOptions(
                seed,
                SelectedOsOption.Value,
                SelectedEngine,
                Timezone: NullIfWhiteSpace(Timezone),
                Locale: NullIfWhiteSpace(Locale),
                WebRtcPolicy: SelectedWebRtcOption.Value));

        fp.Seed = seed;
        fp.Timezone = TimezoneLocaleHelper.NormalizeForStorage(Timezone);
        fp.Locale = TimezoneLocaleHelper.NormalizeForStorage(Locale);
        if (string.IsNullOrEmpty(fp.Locale))
        {
            fp.AcceptLanguage = string.Empty;
        }
        fp.WebRtcPolicy = SelectedWebRtcOption.Value;

        if (IsPortableCoreSelected)
        {
            if (!HardwarePresets.AllowedDeviceMemoryValues.Contains(DeviceMemoryGb))
            {
                error = "DeviceMemory phải là 2, 4, 8 hoặc 16 GB.";
                return false;
            }

            if (HardwareConcurrency < 1)
            {
                error = "HardwareConcurrency phải lớn hơn hoặc bằng 1.";
                return false;
            }

            if (!TryParseNoise(CanvasNoiseText, "Canvas", out var canvas, out error) ||
                !TryParseNoise(AudioNoiseText, "Audio", out var audio, out error) ||
                !TryParseNoise(ClientRectsNoiseText, "ClientRects", out var rects, out error))
            {
                return false;
            }

            fp.HardwareConcurrency = HardwareConcurrency;
            fp.DeviceMemoryGb = DeviceMemoryGb;
            fp.Noise = new NoiseFingerprint(canvas, audio, rects);
            if (!string.IsNullOrWhiteSpace(UserAgent))
            {
                fp.UserAgent = UserAgent.Trim();
            }

            if (!string.IsNullOrWhiteSpace(WebGlVendor) || !string.IsNullOrWhiteSpace(WebGlRenderer))
            {
                var vendor = WebGlVendor.Trim();
                var renderer = WebGlRenderer.Trim();
                fp.WebGl = new WebGlFingerprint(vendor, renderer, vendor, renderer);
            }
        }

        var violations = FingerprintConsistencyValidator.Validate(fp);
        if (violations.Count > 0)
        {
            error = $"Fingerprint không nhất quán: {string.Join("; ", violations)}";
            return false;
        }

        json = fp.ToJson();
        return true;
    }

    private async Task LoadCatalogsAsync(CancellationToken cancellationToken)
    {
        var groups = await _groupRepository.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var tags = await _tagRepository.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var proxies = await _proxyRepository.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var vpns = _vpnProfileRepository is not null
            ? await _vpnProfileRepository.GetAllAsync(cancellationToken).ConfigureAwait(false)
            : [];
        var cores = await _coreRepository.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var extensions = await _extensionRepository.GetAllAsync(cancellationToken).ConfigureAwait(false);

        _dispatchToUi(() =>
        {
            _allCores = cores.ToList();
            _allProxies = proxies.ToList();
            _allVpns = vpns.ToList();

            GroupOptions.Clear();
            GroupOptions.Add(new("Chưa phân nhóm", null));
            foreach (var g in groups)
            {
                GroupOptions.Add(new(g.Name, g.Id));
            }

            ProxyOptions.Clear();
            ProxyOptions.Add(new("Chọn Proxy từ kho...", null));
            foreach (var p in proxies)
            {
                var cc = string.IsNullOrWhiteSpace(p.CountryCode) ? string.Empty : $" [{p.CountryCode}]";
                ProxyOptions.Add(new($"{p.ProxyType} {p.Host}:{p.Port}{cc}", p.Id));
            }

            RebuildVpnOptions(SelectedVpnOption?.Value);
            OnPropertyChanged(nameof(HasNoVpns));

            TagOptions.Clear();
            foreach (var t in tags)
            {
                TagOptions.Add(new SelectableGuidItem(t.Id, t.Name));
            }

            ExtensionOptions.Clear();
            foreach (var ext in extensions)
            {
                var ver = string.IsNullOrWhiteSpace(ext.Version) ? string.Empty : $" (v{ext.Version})";
                ExtensionOptions.Add(new SelectableGuidItem(ext.Id, $"{ext.Name}{ver}"));
            }
        });
    }

    private void RebuildVpnOptions(Guid? preferredVpnId)
    {
        VpnOptions.Clear();
        VpnOptions.Add(new("Chọn cấu hình VPN từ kho...", null));
        foreach (var v in _allVpns)
        {
            var proto = VpnRowViewModel.FormatProtocolBadge(v.Protocol);
            var cc = string.IsNullOrWhiteSpace(v.CountryCode) ? string.Empty : $" [{v.CountryCode.ToUpperInvariant()}]";
            var status = v.Status == VpnStatus.Live ? " • Live" : v.Status == VpnStatus.Dead ? " • Dead" : string.Empty;
            VpnOptions.Add(new($"{v.Name} ({proto}){cc}{status}", v.Id));
        }

        SelectedVpnOption = VpnOptions.FirstOrDefault(o => o.Value == preferredVpnId) ?? VpnOptions[0];
        OnPropertyChanged(nameof(HasNoVpns));
    }

    private void RebuildPortableCoreOptions(Guid? preferredCoreId)
    {
        PortableCoreOptions.Clear();
        PortableCoreOptions.Add(new("Lõi Portable mặc định", null));
        foreach (var core in _allCores.Where(c => c.EngineType == BrowserEngineType.PortableChromium && !c.IsSystemBrowser))
        {
            var tag = core.IsDefault ? " (Mặc định)" : string.Empty;
            PortableCoreOptions.Add(new($"{core.Name} {core.Version}{tag}", core.Id));
        }

        SelectedPortableCoreOption = PortableCoreOptions.FirstOrDefault(o => o.Value == preferredCoreId)
            ?? PortableCoreOptions[0];
    }

    private static bool TryParseNoise(string text, string label, out double value, out string? error)
    {
        error = null;
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) ||
            double.IsNaN(value) || double.IsInfinity(value) || value < 0.0 || value >= 1.0)
        {
            error = $"Giá trị noise {label} phải nằm trong khoảng [0, 1) (0 = Real).";
            return false;
        }

        return true;
    }

    private static IReadOnlyList<Guid> ParseGuidList(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<Guid[]>(json) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private void ApplyResourceLimitsToFields(ResourceLimitConfig limits)
    {
        BlockImages = limits.BlockImages;
        BlockMedia = limits.BlockMedia;
        BlockFonts = limits.BlockFonts;
        DisableGpu = limits.DisableGpu;
        BlockedUrlPatternsText = limits.BlockedUrlPatterns.Count > 0
            ? string.Join(Environment.NewLine, limits.BlockedUrlPatterns)
            : string.Empty;
        SelectedCpuPriorityOption = CpuPriorityOptions.FirstOrDefault(o => o.Value == limits.CpuPriority)
            ?? CpuPriorityOptions[0];
        MaxMemoryMb = Math.Max(0, limits.MaxMemoryMb);
        var prevSuppress = _suppressEngineSideEffects;
        _suppressEngineSideEffects = true;
        try
        {
            SelectedRamOptimizationModeOption = RamOptimizationModeOptions.FirstOrDefault(o => o.Value == limits.RamOptimizationMode)
                ?? RamOptimizationModeOptions[1];
            AutoPurgeEnabled = limits.AutoPurgeEnabled;
            AutoPurgeIntervalSeconds = Math.Max(0, limits.AutoPurgeIntervalSeconds);
        }
        finally
        {
            _suppressEngineSideEffects = prevSuppress;
        }
    }

    private ResourceLimitConfig BuildResourceLimitsFromFields()
    {
        var patterns = (BlockedUrlPatternsText ?? string.Empty)
            .Split(["\r\n", "\n", "\r"], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return new ResourceLimitConfig
        {
            BlockImages = BlockImages,
            BlockMedia = BlockMedia,
            BlockFonts = BlockFonts,
            DisableGpu = DisableGpu,
            BlockedUrlPatterns = patterns,
            CpuPriority = SelectedCpuPriorityOption.Value,
            MaxMemoryMb = MaxMemoryMb,
            RamOptimizationMode = SelectedRamOptimizationModeOption.Value,
            AutoPurgeEnabled = AutoPurgeEnabled,
            AutoPurgeIntervalSeconds = Math.Max(0, AutoPurgeIntervalSeconds),
        };
    }

    private static string? NullIfWhiteSpace(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
