using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Fingerprint;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Desktop.ViewModels;

public sealed partial class ProfileEditorViewModel : ViewModelBase
{
    public const string BraveShieldsSettingPrefix = "brave.disable_shields.";

    private readonly IProfileRepository _profileRepository;
    private readonly IGroupRepository _groupRepository;
    private readonly ITagRepository _tagRepository;
    private readonly IProxyRepository _proxyRepository;
    private readonly IBrowserCoreRepository _coreRepository;
    private readonly IExtensionRepository _extensionRepository;
    private readonly IAppSettingsRepository _settingsRepository;
    private readonly IProfileStorageService _profileStorage;
    private readonly IFingerprintGenerator _fingerprintGenerator;
    private readonly IAutoProfileConfigurator? _autoProfileConfigurator;
    private readonly IBrowserDependencyService? _browserDependencyService;
    private readonly Func<Task>? _onSaved;
    private readonly Action<Action> _dispatchToUi;

    private List<BrowserCore> _allCores = [];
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
        IBrowserDependencyService? browserDependencyService = null)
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
        _coreRepository = coreRepository;
        _extensionRepository = extensionRepository;
        _settingsRepository = settingsRepository;
        _profileStorage = profileStorage;
        _fingerprintGenerator = fingerprintGenerator;
        _autoProfileConfigurator = autoProfileConfigurator;
        _browserDependencyService = browserDependencyService;
        _onSaved = onSaved;
        _dispatchToUi = dispatchToUi ?? (action => action());

        EngineOptions =
        [
            new("Google Chrome", BrowserEngineType.Chrome),
            new("Microsoft Edge", BrowserEngineType.Edge),
            new("Brave Browser", BrowserEngineType.Brave),
            new("Cốc Cốc", BrowserEngineType.CocCoc),
            new("Portable Chromium (Antidetect C++)", BrowserEngineType.PortableChromium),
        ];

        OsOptions =
        [
            new("Windows 10/11", FingerprintOs.Windows),
            new("macOS (Apple Silicon)", FingerprintOs.MacOS),
            new("Linux x86_64", FingerprintOs.Linux),
        ];

        WebRtcPolicyOptions =
        [
            new("Disable Non-Proxied UDP", WebRtcPolicy.DisableNonProxiedUdp),
            new("Proxy Only", WebRtcPolicy.ProxyOnly),
            new("Disabled", WebRtcPolicy.Disabled),
            new("Default", WebRtcPolicy.Default),
        ];

        DeviceMemoryOptions = [2, 4, 8, 16];

        CookieFormatOptions =
        [
            new("JSON (EditThisCookie / Playwright)", CookieFormat.Json),
            new("Netscape (cookies.txt)", CookieFormat.Netscape),
        ];

        CpuPriorityOptions =
        [
            new("Normal", ProcessCpuPriority.Normal),
            new("Below Normal", ProcessCpuPriority.BelowNormal),
            new("Idle", ProcessCpuPriority.Idle),
        ];

        _selectedEngineOption = EngineOptions[0];
        _selectedOsOption = OsOptions[0];
        _selectedWebRtcOption = WebRtcPolicyOptions[0];
        _selectedCookieFormatOption = CookieFormatOptions[0];
        _selectedCpuPriorityOption = CpuPriorityOptions[0];
    }

    public static string GetBraveShieldsSettingKey(Guid profileId) => $"{BraveShieldsSettingPrefix}{profileId:D}";

    public IReadOnlyList<FilterOption<BrowserEngineType>> EngineOptions { get; }
    public IReadOnlyList<FilterOption<FingerprintOs>> OsOptions { get; }
    public IReadOnlyList<FilterOption<WebRtcPolicy>> WebRtcPolicyOptions { get; }
    public IReadOnlyList<int> DeviceMemoryOptions { get; }
    public IReadOnlyList<FilterOption<CookieFormat>> CookieFormatOptions { get; }
    public IReadOnlyList<FilterOption<ProcessCpuPriority>> CpuPriorityOptions { get; }

    public ObservableCollection<FilterOption<Guid?>> GroupOptions { get; } = [];
    public ObservableCollection<FilterOption<Guid?>> ProxyOptions { get; } = [];
    public ObservableCollection<FilterOption<Guid?>> PortableCoreOptions { get; } = [];
    public ObservableCollection<SelectableGuidItem> TagOptions { get; } = [];
    public ObservableCollection<SelectableGuidItem> ExtensionOptions { get; } = [];

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    private ProfileEditorMode _mode = ProfileEditorMode.Create;

    [ObservableProperty]
    private string _title = "Create Profile";

    [ObservableProperty]
    private Guid? _editingProfileId;

    [ObservableProperty]
    private Guid? _sourceProfileId;

    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedEngine))]
    [NotifyPropertyChangedFor(nameof(IsPortableCoreSelected))]
    [NotifyPropertyChangedFor(nameof(IsBraveSelected))]
    private FilterOption<BrowserEngineType> _selectedEngineOption;

    [ObservableProperty]
    private FilterOption<Guid?>? _selectedPortableCoreOption;

    [ObservableProperty]
    private FilterOption<Guid?>? _selectedGroupOption;

    [ObservableProperty]
    private FilterOption<Guid?>? _selectedProxyOption;

    [ObservableProperty]
    private FilterOption<FingerprintOs> _selectedOsOption;

    [ObservableProperty]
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
    private string _canvasNoiseText = "0.5";

    [ObservableProperty]
    private string _audioNoiseText = "0.5";

    [ObservableProperty]
    private string _clientRectsNoiseText = "0.5";

    [ObservableProperty]
    private int _hardwareConcurrency = 8;

    [ObservableProperty]
    private int _deviceMemoryGb = 8;

    [ObservableProperty]
    private string _timezone = "UTC";

    [ObservableProperty]
    private string _locale = "en-US";

    [ObservableProperty]
    private string _startupUrl = string.Empty;

    [ObservableProperty]
    private string _notes = string.Empty;

    [ObservableProperty]
    private FilterOption<CookieFormat> _selectedCookieFormatOption;

    [ObservableProperty]
    private string _cookieFilePath = string.Empty;

    [ObservableProperty]
    private string _cookieStatusMessage = string.Empty;

    [ObservableProperty]
    private string _validationError = string.Empty;

    [ObservableProperty]
    private bool _isSaving;

    [ObservableProperty]
    private bool _isAdvancedExpanded;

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
    private int _maxMemoryMb;

    public BrowserEngineType SelectedEngine => SelectedEngineOption.Value;
    public bool IsPortableCoreSelected => SelectedEngine == BrowserEngineType.PortableChromium;
    public bool IsBraveSelected => SelectedEngine == BrowserEngineType.Brave;
    public bool CanManageCookiesNow => Mode == ProfileEditorMode.Edit && EditingProfileId.HasValue;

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
                Title = "Create Profile";
                EditingProfileId = null;
                SourceProfileId = null;
                Name = string.Empty;
                SelectedEngineOption = EngineOptions[0];
                SelectedOsOption = OsOptions[0];
                SelectedGroupOption = GroupOptions.FirstOrDefault();
                SelectedProxyOption = ProxyOptions.FirstOrDefault();
                SelectedWebRtcOption = WebRtcPolicyOptions[0];
                DisableBraveShieldsAndRewards = true;
                StartupUrl = string.Empty;
                Notes = string.Empty;
                CookieFilePath = string.Empty;
                CookieStatusMessage = string.Empty;
                ValidationError = string.Empty;
                AutoConfigMessage = string.Empty;
                IsAdvancedExpanded = false;
                ApplyResourceLimitsToFields(new ResourceLimitConfig());
                RebuildPortableCoreOptions(null);
            }
            finally
            {
                _suppressEngineSideEffects = false;
            }

            OnPropertyChanged(nameof(CanManageCookiesNow));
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
        await LoadCatalogsAsync(cancellationToken).ConfigureAwait(false);

        _dispatchToUi(() =>
        {
            PopulateFromProfile(profile, tagIds, bravePref, ProfileEditorMode.Edit);
            OnPropertyChanged(nameof(CanManageCookiesNow));
            IsOpen = true;
        });
    }

    public async Task OpenForCloneAsync(Guid sourceProfileId, CancellationToken cancellationToken = default)
    {
        var profile = await _profileRepository.GetByIdAsync(sourceProfileId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Profile '{sourceProfileId}' not found.");
        var tagIds = await _profileRepository.GetTagIdsAsync(sourceProfileId, cancellationToken).ConfigureAwait(false);
        var bravePref = await _settingsRepository.GetAsync(GetBraveShieldsSettingKey(sourceProfileId), cancellationToken).ConfigureAwait(false);
        await LoadCatalogsAsync(cancellationToken).ConfigureAwait(false);

        _dispatchToUi(() =>
        {
            PopulateFromProfile(profile, tagIds, bravePref, ProfileEditorMode.Clone);
            Name = $"{profile.Name} (Copy)";
            OnPropertyChanged(nameof(CanManageCookiesNow));
            IsOpen = true;
        });
    }

    [RelayCommand]
    public void RandomFingerprint() => GenerateRandomFingerprint(keepSeed: false);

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
                        SelectedProxyOption = ProxyOptions.FirstOrDefault(p => p.Value == draft.ProxyId.Value) ?? ProxyOptions.FirstOrDefault();
                    }

                    ApplyFingerprintToFields(draftFp);
                    ApplyResourceLimitsToFields(new ResourceLimitConfig());
                    DisableBraveShieldsAndRewards = true;
                    AutoConfigMessage = $"Đã tự cấu hình: {draft.BrowserEngine}, {draftFp.TargetOs}" +
                                        (draft.ProxyId.HasValue ? ", đã chọn Proxy Live ít dùng nhất." : ", Direct.");
                }
                finally
                {
                    _suppressEngineSideEffects = false;
                }
            });
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => ValidationError = $"Auto-configure failed: {ex.Message}");
        }
    }

    [RelayCommand]
    public void Cancel()
    {
        IsOpen = false;
        ValidationError = string.Empty;
        CookieStatusMessage = string.Empty;
    }

    [RelayCommand]
    public async Task ImportCookiesAsync()
    {
        if (!CanManageCookiesNow)
        {
            CookieStatusMessage = "Save the profile first before importing cookies.";
            return;
        }

        if (string.IsNullOrWhiteSpace(CookieFilePath))
        {
            CookieStatusMessage = "Enter a cookie file path to import.";
            return;
        }

        try
        {
            var count = await _profileStorage.ImportCookiesAsync(
                EditingProfileId!.Value,
                SelectedEngine,
                CookieFilePath.Trim(),
                SelectedCookieFormatOption.Value).ConfigureAwait(false);
            _dispatchToUi(() => CookieStatusMessage = $"Imported {count} cookie(s) ({SelectedCookieFormatOption.Value}).");
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => CookieStatusMessage = $"Cookie import failed: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task ExportCookiesAsync()
    {
        if (!CanManageCookiesNow)
        {
            CookieStatusMessage = "Save the profile first before exporting cookies.";
            return;
        }

        if (string.IsNullOrWhiteSpace(CookieFilePath))
        {
            CookieStatusMessage = "Enter a destination file path to export cookies.";
            return;
        }

        try
        {
            var count = await _profileStorage.ExportCookiesAsync(
                EditingProfileId!.Value,
                SelectedEngine,
                CookieFilePath.Trim(),
                SelectedCookieFormatOption.Value).ConfigureAwait(false);
            _dispatchToUi(() => CookieStatusMessage = $"Exported {count} cookie(s) ({SelectedCookieFormatOption.Value}).");
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => CookieStatusMessage = $"Cookie export failed: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task SaveAsync()
    {
        ValidationError = string.Empty;
        if (string.IsNullOrWhiteSpace(Name))
        {
            ValidationError = "Profile name is required.";
            return;
        }

        if (!TryBuildValidatedFingerprint(out var fpJson, out var seed, out var fpError))
        {
            ValidationError = fpError!;
            return;
        }

        if (MaxMemoryMb < 0)
        {
            ValidationError = "Max Memory (MB) cannot be negative (use 0 for unlimited).";
            return;
        }

        var resourceLimits = BuildResourceLimitsFromFields();
        var limitErrors = resourceLimits.Validate();
        if (limitErrors.Count > 0)
        {
            ValidationError = string.Join("; ", limitErrors);
            return;
        }
        var resourceLimitJson = resourceLimits.ToJson();

        IsSaving = true;
        try
        {
            var selectedTagIds = TagOptions.Where(t => t.IsSelected).Select(t => t.Value).ToArray();
            var selectedExtIds = ExtensionOptions.Where(e => e.IsSelected).Select(e => e.Value).ToArray();
            var extJson = JsonSerializer.Serialize(selectedExtIds);
            var selectedCoreId = IsPortableCoreSelected ? SelectedPortableCoreOption?.Value : null;

            Guid savedProfileId;
            if (Mode == ProfileEditorMode.Edit && EditingProfileId.HasValue)
            {
                var profile = await _profileRepository.GetByIdAsync(EditingProfileId.Value).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("Profile no longer exists.");

                var engineChanged = profile.BrowserEngine != SelectedEngine;
                profile.Name = Name.Trim();
                profile.BrowserEngine = SelectedEngine;
                profile.BrowserCoreId = selectedCoreId;
                profile.GroupId = SelectedGroupOption?.Value;
                profile.ProxyId = SelectedProxyOption?.Value;
                profile.FingerprintSeed = seed;
                profile.FingerprintJson = fpJson;
                profile.ResourceLimitJson = resourceLimitJson;
                profile.ExtensionIdsJson = extJson;
                profile.StartupUrl = NullIfWhiteSpace(StartupUrl);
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
                    Name = Name.Trim(),
                    BrowserEngine = SelectedEngine,
                    BrowserCoreId = selectedCoreId,
                    GroupId = SelectedGroupOption?.Value,
                    ProxyId = SelectedProxyOption?.Value,
                    UserDataDir = userDataDir,
                    FingerprintSeed = seed,
                    FingerprintJson = fpJson,
                    ResourceLimitJson = resourceLimitJson,
                    ExtensionIdsJson = extJson,
                    StartupUrl = NullIfWhiteSpace(StartupUrl),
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

            _dispatchToUi(() => IsOpen = false);
            if (_onSaved is not null)
            {
                await _onSaved().ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => ValidationError = $"Failed to save profile: {ex.Message}");
        }
        finally
        {
            _dispatchToUi(() => IsSaving = false);
        }
    }

    private void PopulateFromProfile(Profile profile, IReadOnlyList<Guid> tagIds, string? bravePref, ProfileEditorMode mode)
    {
        _suppressEngineSideEffects = true;
        try
        {
            Mode = mode;
            Title = mode == ProfileEditorMode.Clone ? "Clone Profile" : "Edit Profile";
            EditingProfileId = mode == ProfileEditorMode.Edit ? profile.Id : null;
            SourceProfileId = mode == ProfileEditorMode.Clone ? profile.Id : null;
            _sourceEngine = profile.BrowserEngine;

            Name = profile.Name;
            SelectedEngineOption = EngineOptions.FirstOrDefault(o => o.Value == profile.BrowserEngine) ?? EngineOptions[0];
            RebuildPortableCoreOptions(profile.BrowserCoreId);
            SelectedGroupOption = GroupOptions.FirstOrDefault(g => g.Value == profile.GroupId) ?? GroupOptions[0];
            SelectedProxyOption = ProxyOptions.FirstOrDefault(p => p.Value == profile.ProxyId) ?? ProxyOptions[0];
            StartupUrl = profile.StartupUrl ?? string.Empty;
            Notes = profile.Notes ?? string.Empty;
            DisableBraveShieldsAndRewards = !string.Equals(bravePref, "false", StringComparison.OrdinalIgnoreCase);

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

            CookieFilePath = string.Empty;
            CookieStatusMessage = string.Empty;
            ValidationError = string.Empty;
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
        fp.Timezone = string.IsNullOrWhiteSpace(Timezone) ? "UTC" : Timezone.Trim();
        fp.Locale = string.IsNullOrWhiteSpace(Locale) ? "en-US" : Locale.Trim();
        fp.WebRtcPolicy = SelectedWebRtcOption.Value;

        if (IsPortableCoreSelected)
        {
            if (!HardwarePresets.AllowedDeviceMemoryValues.Contains(DeviceMemoryGb))
            {
                error = "DeviceMemory must be one of 2, 4, 8, or 16 GB.";
                return false;
            }

            if (HardwareConcurrency < 1)
            {
                error = "HardwareConcurrency must be at least 1.";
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
            error = $"Inconsistent fingerprint: {string.Join("; ", violations)}";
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
        var cores = await _coreRepository.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var extensions = await _extensionRepository.GetAllAsync(cancellationToken).ConfigureAwait(false);

        _dispatchToUi(() =>
        {
            _allCores = cores.ToList();

            GroupOptions.Clear();
            GroupOptions.Add(new("No Group", null));
            foreach (var g in groups)
            {
                GroupOptions.Add(new(g.Name, g.Id));
            }

            ProxyOptions.Clear();
            ProxyOptions.Add(new("Direct (No Proxy)", null));
            foreach (var p in proxies)
            {
                var cc = string.IsNullOrWhiteSpace(p.CountryCode) ? string.Empty : $" [{p.CountryCode}]";
                ProxyOptions.Add(new($"{p.ProxyType} {p.Host}:{p.Port}{cc}", p.Id));
            }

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

    private void RebuildPortableCoreOptions(Guid? preferredCoreId)
    {
        PortableCoreOptions.Clear();
        PortableCoreOptions.Add(new("Default Portable Core", null));
        foreach (var core in _allCores.Where(c => c.EngineType == BrowserEngineType.PortableChromium && !c.IsSystemBrowser))
        {
            var tag = core.IsDefault ? " (Default)" : string.Empty;
            PortableCoreOptions.Add(new($"{core.Name} {core.Version}{tag}", core.Id));
        }

        SelectedPortableCoreOption = PortableCoreOptions.FirstOrDefault(o => o.Value == preferredCoreId)
            ?? PortableCoreOptions[0];
    }

    private static bool TryParseNoise(string text, string label, out double value, out string? error)
    {
        error = null;
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) ||
            double.IsNaN(value) || double.IsInfinity(value) || value <= 0.0 || value >= 1.0)
        {
            error = $"{label} noise seed must be a number strictly between 0 and 1.";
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
        };
    }

    private static string? NullIfWhiteSpace(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
