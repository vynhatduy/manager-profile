using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Desktop.Services;

namespace ManagerProfile.Desktop.ViewModels;

public sealed partial class VirtualPhoneScreenViewModel : ViewModelBase, IDisposable
{
    private readonly IPhoneManagerService _phoneManager;
    private readonly IScrcpyLauncher? _scrcpyLauncher;
    private readonly Action<Action> _dispatchToUi;
    private readonly Func<string, Task<bool>>? _clipboardWriter;
    private readonly Func<byte[], string, Task<bool>>? _pngFileSaver;
    private readonly Func<Task<string?>>? _apkFilePicker;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private CancellationTokenSource? _pollingCts;
    private bool _disposed;

    public VirtualPhoneScreenViewModel(
        PhoneProfile phone,
        IPhoneManagerService phoneManager,
        Action<Action>? dispatchToUi = null,
        Func<string, Task<bool>>? clipboardWriter = null,
        Func<byte[], string, Task<bool>>? pngFileSaver = null,
        bool enableAutoPolling = true,
        Func<Task<string?>>? apkFilePicker = null,
        IScrcpyLauncher? scrcpyLauncher = null)
    {
        ArgumentNullException.ThrowIfNull(phone);
        ArgumentNullException.ThrowIfNull(phoneManager);

        Phone = phone;
        PhoneId = phone.Id;
        _phoneManager = phoneManager;
        _scrcpyLauncher = scrcpyLauncher;
        _dispatchToUi = dispatchToUi ?? (action => action());
        _clipboardWriter = clipboardWriter;
        _pngFileSaver = pngFileSaver;
        _apkFilePicker = apkFilePicker;
        _status = phone.Status;
        _screenWidth = phone.DeviceSpec.ScreenWidth > 0 ? phone.DeviceSpec.ScreenWidth : 1080;
        _screenHeight = phone.DeviceSpec.ScreenHeight > 0 ? phone.DeviceSpec.ScreenHeight : 2340;
        var session = _phoneManager.GetSession(phone.Id);
        IsRedroidProvider = phone.ProviderId == BuiltInPhoneProviders.RedroidDockerId ||
                            session?.ProviderType == PhoneProviderType.RedroidDocker;
        PollingInterval = IsRedroidProvider ? TimeSpan.FromMilliseconds(400) : TimeSpan.FromMilliseconds(1500);
        _controlEndpoint = session?.ControlEndpoint ??
                           (IsRedroidProvider ? "adb://127.0.0.1" : $"sim://127.0.0.1/{phone.Id:D}");

        if (enableAutoPolling)
        {
            StartPollingLoop();
        }
    }

    public PhoneProfile Phone { get; }
    public Guid PhoneId { get; }
    public bool IsRedroidProvider { get; }
    public TimeSpan PollingInterval { get; }
    public string WindowTitle => $"{Phone.Name} — {Phone.DeviceSpec.DeviceName} ({Phone.OsType} {Phone.DeviceSpec.OsVersion})";
    public string DeviceSubtitle => $"{Phone.DeviceSpec.Brand} {Phone.DeviceSpec.DeviceName} • {Phone.DeviceSpec.Chipset} • {Phone.OsType} {Phone.DeviceSpec.OsVersion}";
    public string OsIconPath => Phone.OsType == PhoneOsType.iOS ? AppIconCatalog.OsIos : AppIconCatalog.OsAndroid;
    public int DeviceScreenWidth => Orientation == PhoneScreenOrientation.Portrait ? Phone.DeviceSpec.ScreenWidth : Phone.DeviceSpec.ScreenHeight;
    public int DeviceScreenHeight => Orientation == PhoneScreenOrientation.Portrait ? Phone.DeviceSpec.ScreenHeight : Phone.DeviceSpec.ScreenWidth;

    public ObservableCollection<InstalledPhoneApp> Apps { get; } = [];
    public ObservableCollection<PhoneEventLogEntry> EventLog { get; } = [];

    [ObservableProperty]
    private byte[] _screenPngBytes = [];

    [ObservableProperty]
    private int _screenWidth;

    [ObservableProperty]
    private int _screenHeight;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DeviceScreenWidth))]
    [NotifyPropertyChangedFor(nameof(DeviceScreenHeight))]
    private PhoneScreenOrientation _orientation = PhoneScreenOrientation.Portrait;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunning))]
    private PhoneStatus _status;

    [ObservableProperty]
    private string _controlEndpoint = string.Empty;

    [ObservableProperty]
    private string _inputText = string.Empty;

    [ObservableProperty]
    private bool _isSidePanelExpanded = true;

    [ObservableProperty]
    private int _selectedSideTab;

    [ObservableProperty]
    private string _cpuText = "—";

    [ObservableProperty]
    private string _ramText = "—";

    [ObservableProperty]
    private double _ramProgressPercent;

    [ObservableProperty]
    private string _batteryText = "—";

    [ObservableProperty]
    private string _networkText = "—";

    [ObservableProperty]
    private string _uptimeText = "0s";

    [ObservableProperty]
    private string _newAppPackageId = string.Empty;

    [ObservableProperty]
    private string _newAppDisplayName = string.Empty;

    [ObservableProperty]
    private string _newAppVersion = "1.0.0";

    [ObservableProperty]
    private string _apkFilePath = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInstallAppError))]
    private string _installAppError = string.Empty;

    [ObservableProperty]
    private string _statusMessage = "Sẵn sàng.";

    public bool IsRunning => Status == PhoneStatus.Running;
    public bool HasAdbEndpoint => !string.IsNullOrWhiteSpace(ControlEndpoint) &&
                                  ControlEndpoint.StartsWith("adb://", StringComparison.OrdinalIgnoreCase);
    public bool HasInstallAppError => !string.IsNullOrEmpty(InstallAppError);

    partial void OnControlEndpointChanged(string value) => OnPropertyChanged(nameof(HasAdbEndpoint));

    [RelayCommand]
    public async Task OpenScrcpyAsync()
    {
        if (!HasAdbEndpoint)
        {
            _dispatchToUi(() => StatusMessage = "Scrcpy chỉ khả dụng cho thiết bị có endpoint adb://.");
            return;
        }

        if (_scrcpyLauncher is null)
        {
            _dispatchToUi(() => StatusMessage = "Chưa cấu hình ScrcpyLauncher. Cài: sudo apt install -y adb scrcpy");
            return;
        }

        try
        {
            var avail = await _scrcpyLauncher.CheckAvailabilityAsync().ConfigureAwait(false);
            if (!avail.IsAvailable)
            {
                _dispatchToUi(() => StatusMessage = $"Chưa cài adb/scrcpy. Chạy: {avail.InstallHint}");
                return;
            }

            var session = await _scrcpyLauncher.OpenAsync(Phone, ControlEndpoint, new ScrcpyLaunchOptions()).ConfigureAwait(false);
            _dispatchToUi(() => StatusMessage = $"Đã mở Scrcpy 60 FPS ({session.Endpoint}).");
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => StatusMessage = $"Không thể mở Scrcpy: {ex.Message}");
        }
    }

    public async Task RefreshScreenAndStateAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed || !await _refreshLock.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        try
        {
            var session = _phoneManager.GetSession(PhoneId);
            var capture = await _phoneManager.CaptureScreenAsync(PhoneId, cancellationToken).ConfigureAwait(false);
            var telemetry = await _phoneManager.GetTelemetryAsync(PhoneId, cancellationToken).ConfigureAwait(false);
            var apps = await _phoneManager.ListAppsAsync(PhoneId, cancellationToken).ConfigureAwait(false);
            var logs = await _phoneManager.GetEventLogAsync(PhoneId, cancellationToken).ConfigureAwait(false);

            _dispatchToUi(() =>
            {
                if (_disposed) return;
                Status = session?.Status ?? PhoneStatus.Stopped;
                ControlEndpoint = session?.ControlEndpoint ?? ControlEndpoint;
                Orientation = capture.Orientation;
                ScreenWidth = capture.Width;
                ScreenHeight = capture.Height;
                ScreenPngBytes = capture.PngBytes;

                if (telemetry is not null)
                {
                    CpuText = $"{telemetry.CpuPercent:0.0}%";
                    RamText = $"{telemetry.RamUsedMb} / {telemetry.RamTotalMb} MB";
                    RamProgressPercent = telemetry.RamTotalMb > 0
                        ? Math.Clamp((double)telemetry.RamUsedMb / telemetry.RamTotalMb * 100.0, 0, 100)
                        : 0;
                    BatteryText = $"{telemetry.BatteryPercent}%{(telemetry.IsCharging ? " (Sạc)" : "")}";
                    NetworkText = $"{telemetry.NetworkType} ({telemetry.SignalStrength}/5)";
                    UptimeText = FormatUptime(telemetry.UptimeSeconds);
                }

                Apps.Clear();
                foreach (var app in apps) Apps.Add(app);

                EventLog.Clear();
                for (var i = logs.Count - 1; i >= 0; i--)
                {
                    EventLog.Add(logs[i]);
                }
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => StatusMessage = $"Lỗi cập nhật màn hình: {ex.Message}");
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    public async Task SendTapAsync(int deviceX, int deviceY)
    {
        try
        {
            await _phoneManager.SendInputAsync(PhoneId, PhoneInputCommand.Tap(deviceX, deviceY)).ConfigureAwait(false);
            _dispatchToUi(() => StatusMessage = $"Đã gửi Tap ({deviceX}, {deviceY}).");
            await RefreshScreenAndStateAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => StatusMessage = $"Lỗi gửi Tap: {ex.Message}");
        }
    }

    public async Task SendSwipeAsync(int startX, int startY, int endX, int endY, int durationMs = 300)
    {
        try
        {
            await _phoneManager.SendInputAsync(
                PhoneId,
                PhoneInputCommand.Swipe(startX, startY, endX, endY, durationMs)).ConfigureAwait(false);
            _dispatchToUi(() => StatusMessage = $"Đã gửi Swipe ({startX},{startY}) → ({endX},{endY}).");
            await RefreshScreenAndStateAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => StatusMessage = $"Lỗi gửi Swipe: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task SendTextAsync()
    {
        if (string.IsNullOrEmpty(InputText))
        {
            return;
        }

        var text = InputText;
        try
        {
            await _phoneManager.SendInputAsync(PhoneId, PhoneInputCommand.InputText(text)).ConfigureAwait(false);
            _dispatchToUi(() =>
            {
                InputText = string.Empty;
                StatusMessage = $"Đã gửi văn bản: \"{text}\".";
            });
            await RefreshScreenAndStateAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => StatusMessage = $"Lỗi gửi văn bản: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task SendKeyAsync(PhoneKeyEvent key)
    {
        try
        {
            await _phoneManager.SendInputAsync(PhoneId, PhoneInputCommand.Key(key)).ConfigureAwait(false);
            _dispatchToUi(() => StatusMessage = $"Đã gửi phím {key}.");
            await RefreshScreenAndStateAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => StatusMessage = $"Lỗi gửi phím {key}: {ex.Message}");
        }
    }

    [RelayCommand]
    public Task KeyBackAsync() => SendKeyAsync(PhoneKeyEvent.Back);

    [RelayCommand]
    public Task KeyHomeAsync() => SendKeyAsync(PhoneKeyEvent.Home);

    [RelayCommand]
    public Task KeyRecentsAsync() => SendKeyAsync(PhoneKeyEvent.Recents);

    [RelayCommand]
    public Task KeyPowerAsync() => SendKeyAsync(PhoneKeyEvent.Power);

    [RelayCommand]
    public Task KeyVolumeUpAsync() => SendKeyAsync(PhoneKeyEvent.VolumeUp);

    [RelayCommand]
    public Task KeyVolumeDownAsync() => SendKeyAsync(PhoneKeyEvent.VolumeDown);

    [RelayCommand]
    public Task RotateScreenAsync() => SendKeyAsync(PhoneKeyEvent.Rotate);

    [RelayCommand]
    public async Task RebootAsync()
    {
        try
        {
            await _phoneManager.RebootAsync(PhoneId).ConfigureAwait(false);
            _dispatchToUi(() => StatusMessage = "Đã khởi động lại thiết bị.");
            await RefreshScreenAndStateAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => StatusMessage = $"Lỗi khởi động lại: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task SaveScreenshotAsync()
    {
        if (ScreenPngBytes.Length == 0)
        {
            await RefreshScreenAndStateAsync().ConfigureAwait(false);
        }

        if (_pngFileSaver is null || ScreenPngBytes.Length == 0)
        {
            return;
        }

        var suggestedName = $"{Phone.DeviceSpec.DeviceName.Replace(' ', '-')}-{DateTime.Now:yyyyMMdd-HHmmss}.png";
        var saved = await _pngFileSaver(ScreenPngBytes, suggestedName).ConfigureAwait(false);
        _dispatchToUi(() => StatusMessage = saved ? $"Đã lưu ảnh chụp màn hình ({suggestedName})." : "Đã hủy lưu ảnh.");
    }

    [RelayCommand]
    public async Task CopyEndpointAsync()
    {
        if (_clipboardWriter is null || string.IsNullOrWhiteSpace(ControlEndpoint)) return;
        var ok = await _clipboardWriter(ControlEndpoint).ConfigureAwait(false);
        _dispatchToUi(() => StatusMessage = ok ? $"Đã sao chép endpoint: {ControlEndpoint}" : "Không thể sao chép endpoint.");
    }

    [RelayCommand]
    public void ToggleSidePanel() => IsSidePanelExpanded = !IsSidePanelExpanded;

    [RelayCommand]
    public async Task BrowseApkAsync()
    {
        if (_apkFilePicker is null) return;
        var selected = await _apkFilePicker().ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(selected))
        {
            _dispatchToUi(() =>
            {
                ApkFilePath = selected;
                InstallAppError = string.Empty;
            });
        }
    }

    [RelayCommand]
    public async Task InstallApkAsync()
    {
        if (string.IsNullOrWhiteSpace(ApkFilePath))
        {
            InstallAppError = "Vui lòng chọn file .apk trước khi cài đặt.";
            return;
        }

        InstallAppError = string.Empty;
        try
        {
            var path = ApkFilePath.Trim();
            var pkgName = Path.GetFileNameWithoutExtension(path);
            var installed = await _phoneManager.InstallAppAsync(
                PhoneId,
                new PhoneInstallAppRequest(pkgName, pkgName, "APK", path)).ConfigureAwait(false);

            _dispatchToUi(() =>
            {
                ApkFilePath = string.Empty;
                StatusMessage = $"Đã cài đặt APK '{installed.DisplayName}'.";
            });
            await RefreshScreenAndStateAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => InstallAppError = ex.Message);
        }
    }

    [RelayCommand]
    public async Task InstallAppAsync()
    {
        var pkgError = InputValidationHelper.ValidatePackageId(NewAppPackageId);
        if (!string.IsNullOrEmpty(pkgError))
        {
            InstallAppError = pkgError;
            return;
        }

        if (string.IsNullOrWhiteSpace(NewAppDisplayName))
        {
            InstallAppError = "Tên hiển thị ứng dụng không được để trống.";
            return;
        }

        InstallAppError = string.Empty;
        try
        {
            var version = string.IsNullOrWhiteSpace(NewAppVersion) ? "1.0.0" : NewAppVersion.Trim();
            var installed = await _phoneManager.InstallAppAsync(
                PhoneId,
                new PhoneInstallAppRequest(NewAppPackageId.Trim(), NewAppDisplayName.Trim(), version)).ConfigureAwait(false);

            _dispatchToUi(() =>
            {
                NewAppPackageId = string.Empty;
                NewAppDisplayName = string.Empty;
                NewAppVersion = "1.0.0";
                StatusMessage = $"Đã cài đặt {installed.DisplayName} ({installed.PackageId}).";
            });
            await RefreshScreenAndStateAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => InstallAppError = ex.Message);
        }
    }

    [RelayCommand]
    public async Task UninstallAppAsync(InstalledPhoneApp? app)
    {
        if (app is null) return;
        if (app.IsSystemApp)
        {
            _dispatchToUi(() => InstallAppError = "Không thể gỡ ứng dụng hệ thống.");
            return;
        }

        InstallAppError = string.Empty;
        try
        {
            await _phoneManager.UninstallAppAsync(PhoneId, app.PackageId).ConfigureAwait(false);
            _dispatchToUi(() => StatusMessage = $"Đã gỡ cài đặt {app.DisplayName}.");
            await RefreshScreenAndStateAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => InstallAppError = ex.Message);
        }
    }

    private void StartPollingLoop()
    {
        _pollingCts = new CancellationTokenSource();
        var token = _pollingCts.Token;
        _ = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(PollingInterval);
            try
            {
                while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
                {
                    await RefreshScreenAndStateAsync(token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
            }
        }, token);
    }

    private static string FormatUptime(long seconds)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}h {ts.Minutes}m {ts.Seconds}s"
            : ts.TotalMinutes >= 1
                ? $"{ts.Minutes}m {ts.Seconds}s"
                : $"{ts.Seconds}s";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            _pollingCts?.Cancel();
            _pollingCts?.Dispose();
        }
        catch
        {
        }

        _refreshLock.Dispose();
    }
}
