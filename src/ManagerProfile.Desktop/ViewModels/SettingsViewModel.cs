using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ManagerProfile.Api;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Desktop.ViewModels;

public sealed partial class SettingsViewModel : ViewModelBase
{
    public const string ApiPortKey = "api.port";
    public const string ThemeKey = "ui.theme";
    public const string ProfilesDirKey = "storage.profiles_dir";
    public const string CoresDirKey = "storage.cores_dir";
    public const string TilingModeKey = "tiling.mode";
    public const string TilingRowsKey = "tiling.rows";
    public const string TilingColumnsKey = "tiling.columns";
    public const string TilingPaddingKey = "tiling.padding";
    public const string TilingGapKey = "tiling.gap";
    public const string TilingCascadeOffsetXKey = "tiling.cascade_offset_x";
    public const string TilingCascadeOffsetYKey = "tiling.cascade_offset_y";

    private readonly IAppSettingsRepository _settingsRepository;
    private readonly string _defaultProfilesDir;
    private readonly string _defaultCoresDir;
    private readonly Action<bool>? _onThemeChanged;
    private readonly Action<WindowLayoutOptions>? _onTilingOptionsChanged;
    private readonly Action<Action> _dispatchToUi;

    public SettingsViewModel(
        IAppSettingsRepository settingsRepository,
        string defaultProfilesDir,
        string defaultCoresDir,
        Action<bool>? onThemeChanged = null,
        Action<WindowLayoutOptions>? onTilingOptionsChanged = null,
        Action<Action>? dispatchToUi = null)
    {
        ArgumentNullException.ThrowIfNull(settingsRepository);

        _settingsRepository = settingsRepository;
        _defaultProfilesDir = defaultProfilesDir;
        _defaultCoresDir = defaultCoresDir;
        _onThemeChanged = onThemeChanged;
        _onTilingOptionsChanged = onTilingOptionsChanged;
        _dispatchToUi = dispatchToUi ?? (action => action());

        ThemeOptions = ["Dark", "Light"];
        TilingModeOptions =
        [
            new("Auto Grid", WindowLayoutMode.AutoGrid),
            new("Custom Grid (N×M)", WindowLayoutMode.CustomGrid),
            new("Cascade", WindowLayoutMode.Cascade),
        ];

        _selectedTheme = ThemeOptions[0];
        _selectedTilingModeOption = TilingModeOptions[0];
        _profilesDirectory = defaultProfilesDir;
        _coresDirectory = defaultCoresDir;
    }

    public IReadOnlyList<string> ThemeOptions { get; }
    public IReadOnlyList<FilterOption<WindowLayoutMode>> TilingModeOptions { get; }

    [ObservableProperty]
    private int _apiPort = LocalApiDefaults.DefaultPort;

    [ObservableProperty]
    private string _selectedTheme;

    [ObservableProperty]
    private string _profilesDirectory;

    [ObservableProperty]
    private string _coresDirectory;

    [ObservableProperty]
    private FilterOption<WindowLayoutMode> _selectedTilingModeOption;

    [ObservableProperty]
    private int _tilingRows = 2;

    [ObservableProperty]
    private int _tilingColumns = 2;

    [ObservableProperty]
    private int _tilingPadding = 8;

    [ObservableProperty]
    private int _tilingGap = 8;

    [ObservableProperty]
    private int _cascadeOffsetX = 36;

    [ObservableProperty]
    private int _cascadeOffsetY = 32;

    [ObservableProperty]
    private string _validationError = string.Empty;

    [ObservableProperty]
    private string _feedbackMessage = string.Empty;

    public WindowLayoutOptions BuildTilingOptions() => new()
    {
        Mode = SelectedTilingModeOption.Value,
        Rows = Math.Max(1, TilingRows),
        Columns = Math.Max(1, TilingColumns),
        Padding = Math.Max(0, TilingPadding),
        Gap = Math.Max(0, TilingGap),
        CascadeOffsetX = Math.Max(0, CascadeOffsetX),
        CascadeOffsetY = Math.Max(0, CascadeOffsetY),
    };

    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        var apiPortRaw = await _settingsRepository.GetAsync(ApiPortKey, cancellationToken).ConfigureAwait(false);
        var themeRaw = await _settingsRepository.GetAsync(ThemeKey, cancellationToken).ConfigureAwait(false);
        var profilesRaw = await _settingsRepository.GetAsync(ProfilesDirKey, cancellationToken).ConfigureAwait(false);
        var coresRaw = await _settingsRepository.GetAsync(CoresDirKey, cancellationToken).ConfigureAwait(false);
        var modeRaw = await _settingsRepository.GetAsync(TilingModeKey, cancellationToken).ConfigureAwait(false);
        var rowsRaw = await _settingsRepository.GetAsync(TilingRowsKey, cancellationToken).ConfigureAwait(false);
        var colsRaw = await _settingsRepository.GetAsync(TilingColumnsKey, cancellationToken).ConfigureAwait(false);
        var padRaw = await _settingsRepository.GetAsync(TilingPaddingKey, cancellationToken).ConfigureAwait(false);
        var gapRaw = await _settingsRepository.GetAsync(TilingGapKey, cancellationToken).ConfigureAwait(false);
        var offXRaw = await _settingsRepository.GetAsync(TilingCascadeOffsetXKey, cancellationToken).ConfigureAwait(false);
        var offYRaw = await _settingsRepository.GetAsync(TilingCascadeOffsetYKey, cancellationToken).ConfigureAwait(false);

        _dispatchToUi(() =>
        {
            ApiPort = int.TryParse(apiPortRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var port) && port is >= 1 and <= 65535
                ? port
                : LocalApiDefaults.DefaultPort;
            SelectedTheme = string.Equals(themeRaw, "Light", StringComparison.OrdinalIgnoreCase) ? "Light" : "Dark";
            ProfilesDirectory = string.IsNullOrWhiteSpace(profilesRaw) ? _defaultProfilesDir : profilesRaw.Trim();
            CoresDirectory = string.IsNullOrWhiteSpace(coresRaw) ? _defaultCoresDir : coresRaw.Trim();

            if (Enum.TryParse<WindowLayoutMode>(modeRaw, ignoreCase: true, out var mode) && Enum.IsDefined(mode))
            {
                SelectedTilingModeOption = TilingModeOptions.FirstOrDefault(o => o.Value == mode) ?? TilingModeOptions[0];
            }

            TilingRows = ParseIntOrDefault(rowsRaw, 2, min: 1);
            TilingColumns = ParseIntOrDefault(colsRaw, 2, min: 1);
            TilingPadding = ParseIntOrDefault(padRaw, 8, min: 0);
            TilingGap = ParseIntOrDefault(gapRaw, 8, min: 0);
            CascadeOffsetX = ParseIntOrDefault(offXRaw, 36, min: 0);
            CascadeOffsetY = ParseIntOrDefault(offYRaw, 32, min: 0);
            ValidationError = string.Empty;

            _onTilingOptionsChanged?.Invoke(BuildTilingOptions());
        });
    }

    [RelayCommand]
    public async Task SaveAsync()
    {
        ValidationError = string.Empty;
        if (ApiPort < 1 || ApiPort > 65535)
        {
            ValidationError = "Local API Port must be between 1 and 65535.";
            return;
        }

        if (string.IsNullOrWhiteSpace(ProfilesDirectory))
        {
            ValidationError = "Profiles directory cannot be empty.";
            return;
        }

        if (string.IsNullOrWhiteSpace(CoresDirectory))
        {
            ValidationError = "Cores directory cannot be empty.";
            return;
        }

        if (TilingRows < 1 || TilingColumns < 1)
        {
            ValidationError = "Grid rows and columns must be at least 1.";
            return;
        }

        if (TilingPadding < 0 || TilingGap < 0 || CascadeOffsetX < 0 || CascadeOffsetY < 0)
        {
            ValidationError = "Padding, gap, and cascade offsets cannot be negative.";
            return;
        }

        var normalizedTheme = string.Equals(SelectedTheme, "Light", StringComparison.OrdinalIgnoreCase) ? "Light" : "Dark";
        await _settingsRepository.SetAsync(ApiPortKey, ApiPort.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
        await _settingsRepository.SetAsync(ThemeKey, normalizedTheme).ConfigureAwait(false);
        await _settingsRepository.SetAsync(ProfilesDirKey, ProfilesDirectory.Trim()).ConfigureAwait(false);
        await _settingsRepository.SetAsync(CoresDirKey, CoresDirectory.Trim()).ConfigureAwait(false);
        await _settingsRepository.SetAsync(TilingModeKey, SelectedTilingModeOption.Value.ToString()).ConfigureAwait(false);
        await _settingsRepository.SetAsync(TilingRowsKey, TilingRows.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
        await _settingsRepository.SetAsync(TilingColumnsKey, TilingColumns.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
        await _settingsRepository.SetAsync(TilingPaddingKey, TilingPadding.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
        await _settingsRepository.SetAsync(TilingGapKey, TilingGap.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
        await _settingsRepository.SetAsync(TilingCascadeOffsetXKey, CascadeOffsetX.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
        await _settingsRepository.SetAsync(TilingCascadeOffsetYKey, CascadeOffsetY.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);

        var options = BuildTilingOptions();
        _dispatchToUi(() =>
        {
            _onThemeChanged?.Invoke(normalizedTheme == "Dark");
            _onTilingOptionsChanged?.Invoke(options);
            FeedbackMessage = "Settings saved. Theme and window tiling apply immediately; restart app to apply API port or storage path changes.";
        });
    }

    private static int ParseIntOrDefault(string? raw, int fallback, int min) =>
        int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed >= min
            ? parsed
            : fallback;
}
