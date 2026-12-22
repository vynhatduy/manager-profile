using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Desktop.ViewModels;

public sealed partial class SystemBrowserRowViewModel : ObservableObject
{
    private readonly Func<SystemBrowserRowViewModel, Task> _savePathAction;
    private readonly Func<SystemBrowserRowViewModel, Task> _resetPathAction;

    public SystemBrowserRowViewModel(
        BrowserDetectionResult detection,
        Func<SystemBrowserRowViewModel, Task> savePathAction,
        Func<SystemBrowserRowViewModel, Task> resetPathAction)
    {
        _savePathAction = savePathAction;
        _resetPathAction = resetPathAction;
        EngineType = detection.EngineType;
        var badge = BrowserIconCatalog.GetBadge(detection.EngineType);
        EngineAccentHex = badge.AccentHex;
        EngineIconPath = badge.PathData;

        _displayName = detection.DisplayName;
        _isFound = detection.IsFound;
        _version = detection.Version ?? "—";
        _executablePath = detection.ExecutablePath ?? string.Empty;
        _manualPathInput = detection.IsCustomPath ? detection.ExecutablePath ?? string.Empty : string.Empty;
        _source = detection.Source;
        _message = detection.Message ?? string.Empty;

        SavePathCommand = new AsyncRelayCommand(() => _savePathAction(this));
        ResetAutoCommand = new AsyncRelayCommand(() => _resetPathAction(this));
    }

    public BrowserEngineType EngineType { get; }
    public string EngineAccentHex { get; }
    public string EngineIconPath { get; }

    public IAsyncRelayCommand SavePathCommand { get; }
    public IAsyncRelayCommand ResetAutoCommand { get; }

    [ObservableProperty]
    private string _displayName;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusLabel))]
    private bool _isFound;

    [ObservableProperty]
    private string _version;

    [ObservableProperty]
    private string _executablePath;

    [ObservableProperty]
    private string _manualPathInput;

    [ObservableProperty]
    private string _source;

    [ObservableProperty]
    private string _message;

    public string StatusLabel => IsFound ? "Found" : "Missing";

    public void ApplyDetection(BrowserDetectionResult detection)
    {
        DisplayName = detection.DisplayName;
        IsFound = detection.IsFound;
        Version = string.IsNullOrWhiteSpace(detection.Version) ? "—" : detection.Version;
        ExecutablePath = detection.ExecutablePath ?? string.Empty;
        Source = detection.Source;
        Message = detection.Message ?? string.Empty;
    }
}

public sealed partial class PortableCoreRowViewModel : ObservableObject
{
    private readonly Func<PortableCoreRowViewModel, Task> _setDefaultAction;
    private readonly Func<PortableCoreRowViewModel, Task> _uninstallAction;

    public PortableCoreRowViewModel(
        BrowserCore core,
        Func<PortableCoreRowViewModel, Task> setDefaultAction,
        Func<PortableCoreRowViewModel, Task> uninstallAction)
    {
        Core = core;
        _isDefault = core.IsDefault;
        _isInstalled = core.IsInstalled;
        _setDefaultAction = setDefaultAction;
        _uninstallAction = uninstallAction;

        SetDefaultCommand = new AsyncRelayCommand(() => _setDefaultAction(this));
        UninstallCommand = new AsyncRelayCommand(() => _uninstallAction(this));
    }

    public BrowserCore Core { get; }
    public Guid Id => Core.Id;
    public string Name => Core.Name;
    public string Version => Core.Version;
    public string ExecutablePath => Core.ExecutablePath;
    public string ChecksumShort =>
        string.IsNullOrWhiteSpace(Core.ChecksumSha256)
            ? "—"
            : Core.ChecksumSha256.Length > 12 ? $"{Core.ChecksumSha256[..12]}…" : Core.ChecksumSha256;

    public IAsyncRelayCommand SetDefaultCommand { get; }
    public IAsyncRelayCommand UninstallCommand { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DefaultLabel))]
    private bool _isDefault;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InstalledLabel))]
    private bool _isInstalled;

    public string DefaultLabel => IsDefault ? "Default" : "—";
    public string InstalledLabel => IsInstalled ? "Installed" : "Missing";
}

public sealed partial class BrowserCoresViewModel : ViewModelBase
{
    private readonly IBrowserDetector _browserDetector;
    private readonly ICoreManager _coreManager;
    private readonly Action<Action> _dispatchToUi;

    public BrowserCoresViewModel(
        IBrowserDetector browserDetector,
        ICoreManager coreManager,
        Action<Action>? dispatchToUi = null)
    {
        ArgumentNullException.ThrowIfNull(browserDetector);
        ArgumentNullException.ThrowIfNull(coreManager);

        _browserDetector = browserDetector;
        _coreManager = coreManager;
        _dispatchToUi = dispatchToUi ?? (action => action());
    }

    public string CoresDirectory => _coreManager.CoresDirectory;

    public ObservableCollection<SystemBrowserRowViewModel> SystemBrowsers { get; } = [];
    public ObservableCollection<PortableCoreRowViewModel> PortableCores { get; } = [];

    [ObservableProperty]
    private string _coreNameInput = "Fingerprint Chromium";

    [ObservableProperty]
    private string _coreVersionInput = string.Empty;

    [ObservableProperty]
    private string _coreDownloadUrlInput = string.Empty;

    [ObservableProperty]
    private string _coreSha256Input = string.Empty;

    [ObservableProperty]
    private string _coreRelativeExecutableInput = string.Empty;

    [ObservableProperty]
    private bool _setAsDefaultOnInstall = true;

    [ObservableProperty]
    private bool _isInstalling;

    [ObservableProperty]
    private double _installProgressPercent;

    [ObservableProperty]
    private string _installStatusText = string.Empty;

    [ObservableProperty]
    private int _totalCoreCount;

    [ObservableProperty]
    private string _feedbackMessage = string.Empty;

    [RelayCommand]
    public async Task LoadAsync()
    {
        try
        {
            var detections = await _browserDetector.DetectAllAsync().ConfigureAwait(false);
            var portable = await _coreManager.ListInstalledCoresAsync().ConfigureAwait(false);

            _dispatchToUi(() =>
            {
                SystemBrowsers.Clear();
                foreach (var d in detections)
                {
                    SystemBrowsers.Add(new SystemBrowserRowViewModel(d, SaveManualPathAsync, ClearManualPathAsync));
                }

                PortableCores.Clear();
                foreach (var c in portable)
                {
                    PortableCores.Add(new PortableCoreRowViewModel(c, SetDefaultCoreAsync, UninstallCoreAsync));
                }

                TotalCoreCount = detections.Count(d => d.IsFound) + portable.Count(c => c.IsInstalled);
            });
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => FeedbackMessage = $"Failed to load browser cores: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task RescanSystemBrowsersAsync()
    {
        try
        {
            await _browserDetector.SyncSystemBrowsersAsync().ConfigureAwait(false);
            await LoadAsync().ConfigureAwait(false);
            _dispatchToUi(() => FeedbackMessage = "System browser scan completed.");
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => FeedbackMessage = $"Rescan failed: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task ReconcileCoresAsync()
    {
        try
        {
            var updated = await _coreManager.ReconcileInstalledCoresAsync().ConfigureAwait(false);
            await LoadAsync().ConfigureAwait(false);
            _dispatchToUi(() => FeedbackMessage = $"Reconciled portable cores ({updated} updated).");
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => FeedbackMessage = $"Reconcile failed: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task InstallCoreAsync()
    {
        if (IsInstalling)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(CoreNameInput) ||
            string.IsNullOrWhiteSpace(CoreVersionInput) ||
            string.IsNullOrWhiteSpace(CoreDownloadUrlInput))
        {
            FeedbackMessage = "Name, Version, and Download URL are required to install a portable core.";
            return;
        }

        _dispatchToUi(() =>
        {
            IsInstalling = true;
            InstallProgressPercent = 0;
            InstallStatusText = "Starting installation...";
        });

        try
        {
            var progress = new Progress<CoreDownloadProgress>(p =>
            {
                _dispatchToUi(() =>
                {
                    if (p.Percentage.HasValue)
                    {
                        InstallProgressPercent = p.Percentage.Value;
                    }

                    InstallStatusText = $"{p.Stage}: {p.Message}";
                });
            });

            var descriptor = new CorePackageDescriptor
            {
                Name = CoreNameInput.Trim(),
                Version = CoreVersionInput.Trim(),
                DownloadUrl = CoreDownloadUrlInput.Trim(),
                ExpectedSha256 = string.IsNullOrWhiteSpace(CoreSha256Input) ? null : CoreSha256Input.Trim(),
                RelativeExecutablePath = string.IsNullOrWhiteSpace(CoreRelativeExecutableInput) ? null : CoreRelativeExecutableInput.Trim(),
                EngineType = BrowserEngineType.PortableChromium,
                SetAsDefault = SetAsDefaultOnInstall,
            };

            var installed = await _coreManager.InstallCoreAsync(descriptor, progress).ConfigureAwait(false);
            _dispatchToUi(() =>
            {
                InstallProgressPercent = 100;
                InstallStatusText = $"Installed {installed.Name} {installed.Version}.";
                CoreVersionInput = string.Empty;
                CoreDownloadUrlInput = string.Empty;
                CoreSha256Input = string.Empty;
                CoreRelativeExecutableInput = string.Empty;
                FeedbackMessage = $"Installed portable core '{installed.Name} {installed.Version}'.";
            });

            await LoadAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _dispatchToUi(() =>
            {
                InstallStatusText = $"Failed: {ex.Message}";
                FeedbackMessage = $"Core installation failed: {ex.Message}";
            });
        }
        finally
        {
            _dispatchToUi(() => IsInstalling = false);
        }
    }

    private async Task SaveManualPathAsync(SystemBrowserRowViewModel row)
    {
        if (string.IsNullOrWhiteSpace(row.ManualPathInput))
        {
            FeedbackMessage = $"Enter an executable path for {row.DisplayName}.";
            return;
        }

        try
        {
            var detection = await _browserDetector.SetManualPathAsync(row.EngineType, row.ManualPathInput.Trim()).ConfigureAwait(false);
            await _browserDetector.SyncSystemBrowsersAsync().ConfigureAwait(false);
            _dispatchToUi(() =>
            {
                row.ApplyDetection(detection);
                FeedbackMessage = $"Updated manual path for {row.DisplayName}.";
            });
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => FeedbackMessage = $"Failed to set path for {row.DisplayName}: {ex.Message}");
        }
    }

    private async Task ClearManualPathAsync(SystemBrowserRowViewModel row)
    {
        try
        {
            await _browserDetector.ClearManualPathAsync(row.EngineType).ConfigureAwait(false);
            await _browserDetector.SyncSystemBrowsersAsync().ConfigureAwait(false);
            var detection = await _browserDetector.DetectAsync(row.EngineType).ConfigureAwait(false);
            _dispatchToUi(() =>
            {
                row.ManualPathInput = string.Empty;
                row.ApplyDetection(detection);
                FeedbackMessage = $"Reset {row.DisplayName} to auto-detection.";
            });
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => FeedbackMessage = $"Failed to reset path for {row.DisplayName}: {ex.Message}");
        }
    }

    private async Task SetDefaultCoreAsync(PortableCoreRowViewModel row)
    {
        await _coreManager.SetDefaultCoreAsync(row.Id).ConfigureAwait(false);
        await LoadAsync().ConfigureAwait(false);
        _dispatchToUi(() => FeedbackMessage = $"Set '{row.Name} {row.Version}' as default portable core.");
    }

    private async Task UninstallCoreAsync(PortableCoreRowViewModel row)
    {
        try
        {
            await _coreManager.UninstallCoreAsync(row.Id, deleteFiles: true).ConfigureAwait(false);
            await LoadAsync().ConfigureAwait(false);
            _dispatchToUi(() => FeedbackMessage = $"Uninstalled '{row.Name} {row.Version}'.");
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => FeedbackMessage = $"Uninstall failed: {ex.Message}");
        }
    }
}
