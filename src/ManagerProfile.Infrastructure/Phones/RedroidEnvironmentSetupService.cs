using System.Diagnostics;
using System.Text.RegularExpressions;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Phones;

namespace ManagerProfile.Infrastructure.Phones;

public sealed partial class RedroidEnvironmentSetupService : IRedroidEnvironmentService
{
    public const string DefaultLinuxGetDockerUrl = "https://get.docker.com";
    public const string DefaultWindowsDockerDesktopUrl =
        "https://desktop.docker.com/win/main/amd64/Docker%20Desktop%20Installer.exe";
    public const string BinderModprobeHint =
        "sudo modprobe binder_linux devices=\"binder,hwbinder,vndbinder\"";

    private static readonly TimeSpan DefaultDaemonPollTimeout = TimeSpan.FromSeconds(40);
    private static readonly TimeSpan DefaultDaemonPollInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan DefaultPullTimeout = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan DefaultInstallTimeout = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan DefaultCliPullHeartbeatInterval = TimeSpan.FromSeconds(1);

    private readonly IExternalCommandRunner _commandRunner;
    private readonly HttpClient _httpClient;
    private readonly IProfileStoragePathProvider? _storagePathProvider;
    private readonly IDockerImagePullClient? _imagePullClient;
    private readonly Func<bool> _isLinux;
    private readonly Func<bool> _isWindows;
    private readonly Func<bool> _binderExists;
    private readonly Func<string, bool> _directoryWritableProbe;
    private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;
    private readonly TimeSpan _daemonPollTimeout;
    private readonly TimeSpan _daemonPollInterval;
    private readonly TimeSpan _cliPullHeartbeatInterval;
    private readonly string _dockerDesktopExePath;
    private readonly string _linuxGetDockerUrl;
    private readonly string _windowsDockerDesktopUrl;
    private readonly string _currentUserName;
    private readonly string? _cacheDirectoryOverride;

    public RedroidEnvironmentSetupService(
        IExternalCommandRunner commandRunner,
        HttpClient httpClient,
        IProfileStoragePathProvider? storagePathProvider = null,
        Func<bool>? isLinuxPredicate = null,
        Func<bool>? isWindowsPredicate = null,
        Func<bool>? binderExistsPredicate = null,
        Func<string, bool>? directoryWritableProbe = null,
        Func<TimeSpan, CancellationToken, Task>? delayAsync = null,
        TimeSpan? daemonPollTimeout = null,
        TimeSpan? daemonPollInterval = null,
        string? dockerDesktopExePath = null,
        string? linuxGetDockerUrl = null,
        string? windowsDockerDesktopUrl = null,
        string? currentUserName = null,
        string? cacheDirectoryOverride = null,
        IDockerImagePullClient? imagePullClient = null,
        TimeSpan? cliPullHeartbeatInterval = null)
    {
        ArgumentNullException.ThrowIfNull(commandRunner);
        ArgumentNullException.ThrowIfNull(httpClient);

        _commandRunner = commandRunner;
        _httpClient = httpClient;
        _storagePathProvider = storagePathProvider;
        _imagePullClient = imagePullClient;
        _isLinux = isLinuxPredicate ?? OperatingSystem.IsLinux;
        _isWindows = isWindowsPredicate ?? OperatingSystem.IsWindows;
        _binderExists = binderExistsPredicate ?? RedroidDockerPhoneProvider.DefaultBinderExists;
        _directoryWritableProbe = directoryWritableProbe ?? DefaultIsDirectoryWritable;
        _delayAsync = delayAsync ?? Task.Delay;
        _daemonPollTimeout = daemonPollTimeout ?? DefaultDaemonPollTimeout;
        _daemonPollInterval = daemonPollInterval ?? DefaultDaemonPollInterval;
        _cliPullHeartbeatInterval = cliPullHeartbeatInterval ?? DefaultCliPullHeartbeatInterval;
        _dockerDesktopExePath = !string.IsNullOrWhiteSpace(dockerDesktopExePath)
            ? dockerDesktopExePath
            : ResolveDefaultDockerDesktopExePath();
        _linuxGetDockerUrl = string.IsNullOrWhiteSpace(linuxGetDockerUrl) ? DefaultLinuxGetDockerUrl : linuxGetDockerUrl;
        _windowsDockerDesktopUrl = string.IsNullOrWhiteSpace(windowsDockerDesktopUrl)
            ? DefaultWindowsDockerDesktopUrl
            : windowsDockerDesktopUrl;
        _currentUserName = string.IsNullOrWhiteSpace(currentUserName) ? Environment.UserName : currentUserName;
        _cacheDirectoryOverride = cacheDirectoryOverride;
    }

    public async Task<bool> NeedsInteractiveSetupAsync(
        RedroidProviderSettings settings,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var infoRes = await _commandRunner.RunAsync(
            settings.DockerBinary,
            ["info", "--format", "{{.ServerVersion}}"],
            TimeSpan.FromSeconds(10),
            cancellationToken).ConfigureAwait(false);

        if (!infoRes.IsSuccess)
        {
            return true;
        }

        if (_isLinux() && !_binderExists())
        {
            return true;
        }

        var inspectRes = await _commandRunner.RunAsync(
            settings.DockerBinary,
            ["image", "inspect", settings.ImageName, "--format", "{{.Id}}"],
            TimeSpan.FromSeconds(10),
            cancellationToken).ConfigureAwait(false);

        return !inspectRes.IsSuccess;
    }

    public async Task<RedroidSetupResult> EnsureEnvironmentReadyAsync(
        RedroidProviderSettings settings,
        IProgress<RedroidSetupProgress>? progress = null,
        CancellationToken cancellationToken = default,
        string? dataDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var didSetupAnything = false;

        try
        {
            // Step 1: Check Docker CLI & Daemon
            progress?.Report(new RedroidSetupProgress(
                RedroidSetupStage.CheckingDocker,
                null,
                null,
                null,
                "Đang kiểm tra Docker trên máy...",
                settings.DockerBinary));

            var versionRes = await _commandRunner.RunAsync(
                settings.DockerBinary,
                ["--version"],
                TimeSpan.FromSeconds(10),
                cancellationToken).ConfigureAwait(false);

            if (!versionRes.IsSuccess)
            {
                didSetupAnything = true;
                var installOutcome = await InstallDockerAsync(settings, progress, cancellationToken).ConfigureAwait(false);
                if (!installOutcome.Success)
                {
                    ReportTerminal(progress, installOutcome);
                    return installOutcome;
                }
            }
            else
            {
                var infoRes = await _commandRunner.RunAsync(
                    settings.DockerBinary,
                    ["info", "--format", "{{.ServerVersion}}"],
                    TimeSpan.FromSeconds(10),
                    cancellationToken).ConfigureAwait(false);

                if (!infoRes.IsSuccess)
                {
                    didSetupAnything = true;
                    if (IsPermissionDeniedError(infoRes.StandardError))
                    {
                        var permOutcome = await TryFixLinuxDockerGroupPermissionAsync(settings, progress, cancellationToken)
                            .ConfigureAwait(false);
                        if (!permOutcome.Success)
                        {
                            ReportTerminal(progress, permOutcome);
                            return permOutcome;
                        }
                    }
                    else
                    {
                        var daemonOutcome = await StartDockerDaemonAndWaitAsync(settings, progress, cancellationToken)
                            .ConfigureAwait(false);
                        if (!daemonOutcome.Success)
                        {
                            ReportTerminal(progress, daemonOutcome);
                            return daemonOutcome;
                        }
                    }
                }
            }

            // Step 2: Configure Linux binder kernel module & verify data directory writability
            progress?.Report(new RedroidSetupProgress(
                RedroidSetupStage.ConfiguringEnvironment,
                null,
                null,
                null,
                "Đang kiểm tra và thiết lập môi trường chạy Android..."));

            if (_isLinux() && !_binderExists())
            {
                didSetupAnything = true;
                var binderOutcome = await EnsureLinuxBinderLoadedAsync(progress, cancellationToken).ConfigureAwait(false);
                if (!binderOutcome.Success)
                {
                    ReportTerminal(progress, binderOutcome);
                    return binderOutcome;
                }
            }

            if (!string.IsNullOrWhiteSpace(dataDirectory))
            {
                var androidDataDir = Path.Combine(dataDirectory, "data");
                if (!_directoryWritableProbe(androidDataDir))
                {
                    var fail = new RedroidSetupResult(
                        Success: false,
                        RequiredEnvironmentSetup: didSetupAnything,
                        Message: $"Không thể ghi vào thư mục dữ liệu Android '{androidDataDir}'. Vui lòng kiểm tra quyền truy cập thư mục.");
                    ReportTerminal(progress, fail);
                    return fail;
                }
            }

            // Step 3: Check & Pull Redroid image with streaming progress
            progress?.Report(new RedroidSetupProgress(
                RedroidSetupStage.CheckingImage,
                null,
                null,
                null,
                "Đang kiểm tra hệ điều hành Android (Docker Image)...",
                settings.ImageName));

            var inspectRes = await _commandRunner.RunAsync(
                settings.DockerBinary,
                ["image", "inspect", settings.ImageName, "--format", "{{.Id}}"],
                TimeSpan.FromSeconds(15),
                cancellationToken).ConfigureAwait(false);

            if (!inspectRes.IsSuccess)
            {
                didSetupAnything = true;
                if (!settings.AutoPullImage)
                {
                    var disabled = new RedroidSetupResult(
                        Success: false,
                        RequiredEnvironmentSetup: true,
                        Message: $"Chưa có image Redroid '{settings.ImageName}' trên máy và tùy chọn tự tải (AutoPullImage) đang tắt.");
                    ReportTerminal(progress, disabled);
                    return disabled;
                }

                var pullOutcome = await PullImageWithProgressAsync(settings, progress, cancellationToken).ConfigureAwait(false);
                if (!pullOutcome.Success)
                {
                    ReportTerminal(progress, pullOutcome);
                    return pullOutcome;
                }
            }

            return new RedroidSetupResult(
                Success: true,
                RequiredEnvironmentSetup: didSetupAnything,
                Message: didSetupAnything
                    ? $"Môi trường và image '{settings.ImageName}' đã sẵn sàng."
                    : "Docker và image Android đã sẵn sàng.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            var cancelled = new RedroidSetupResult(
                Success: false,
                WasCancelled: true,
                RequiredEnvironmentSetup: didSetupAnything,
                Message: "Đã hủy thiết lập môi trường Android.");
            ReportTerminal(progress, cancelled);
            return cancelled;
        }
        catch (Exception ex)
        {
            var failed = new RedroidSetupResult(
                Success: false,
                RequiredEnvironmentSetup: didSetupAnything,
                Message: $"Không thể thiết lập môi trường Android: {ex.Message}",
                Detail: ex.Message);
            ReportTerminal(progress, failed);
            return failed;
        }
    }

    private async Task<RedroidSetupResult> InstallDockerAsync(
        RedroidProviderSettings settings,
        IProgress<RedroidSetupProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (_isLinux())
        {
            return await InstallDockerOnLinuxAsync(settings, progress, cancellationToken).ConfigureAwait(false);
        }

        if (_isWindows())
        {
            return await InstallDockerOnWindowsAsync(settings, progress, cancellationToken).ConfigureAwait(false);
        }

        return new RedroidSetupResult(
            Success: false,
            RequiredEnvironmentSetup: true,
            Message: "Hệ điều hành này chưa hỗ trợ tự động cài đặt Docker. Vui lòng cài Docker Desktop (hoặc OrbStack), mở ứng dụng Docker rồi bấm Thử lại.");
    }

    private async Task<RedroidSetupResult> InstallDockerOnLinuxAsync(
        RedroidProviderSettings settings,
        IProgress<RedroidSetupProgress>? progress,
        CancellationToken cancellationToken)
    {
        var cacheDir = ResolveCacheDirectory();
        Directory.CreateDirectory(cacheDir);
        var scriptPath = Path.Combine(cacheDir, "get-docker.sh");
        var partPath = $"{scriptPath}.part";

        try
        {
            progress?.Report(new RedroidSetupProgress(
                RedroidSetupStage.DownloadingDocker,
                0,
                0,
                null,
                "Đang tải bộ cài Docker cho Linux...",
                _linuxGetDockerUrl));

            await DownloadFileWithProgressAsync(
                _linuxGetDockerUrl,
                partPath,
                scriptPath,
                "Đang tải script cài đặt Docker...",
                progress,
                cancellationToken).ConfigureAwait(false);

            var header = await File.ReadAllTextAsync(scriptPath, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(header) || !header.TrimStart().StartsWith("#!", StringComparison.Ordinal))
            {
                TryDeleteFile(scriptPath);
                return new RedroidSetupResult(
                    Success: false,
                    RequiredEnvironmentSetup: true,
                    Message: "Tệp cài đặt Docker tải về không hợp lệ (có thể bị chặn mạng/proxy). Vui lòng thử lại hoặc cài Docker thủ công.");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            TryDeleteFile(partPath);
            throw;
        }
        catch (Exception ex)
        {
            TryDeleteFile(partPath);
            return new RedroidSetupResult(
                Success: false,
                RequiredEnvironmentSetup: true,
                Message: $"Không thể tải bộ cài Docker cho Linux: {ex.Message}",
                Detail: ex.Message);
        }

        progress?.Report(new RedroidSetupProgress(
            RedroidSetupStage.InstallingDocker,
            null,
            null,
            null,
            "Đang cài đặt Docker (vui lòng nhập mật khẩu quản trị nếu hộp thoại hệ thống hiện lên)...",
            scriptPath));

        var sanitizedUser = SanitizeLinuxUsername(_currentUserName);
        const string installShell =
            "sh \"$1\" && systemctl enable --now docker && if [ -n \"$2\" ]; then usermod -aG docker \"$2\"; fi";
        var installRes = await _commandRunner.RunStreamingAsync(
            "pkexec",
            ["sh", "-c", installShell, "_", scriptPath, sanitizedUser],
            onOutputLine: line => ReportTechnicalLine(RedroidSetupStage.InstallingDocker, "Đang cài đặt Docker...", line, progress),
            onErrorLine: line => ReportTechnicalLine(RedroidSetupStage.InstallingDocker, "Đang cài đặt Docker...", line, progress),
            timeout: DefaultInstallTimeout,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (!installRes.IsSuccess)
        {
            if (IsPermissionElevationDenied(installRes))
            {
                return new RedroidSetupResult(
                    Success: false,
                    RequiredEnvironmentSetup: true,
                    Message: "Bạn đã từ chối cấp quyền quản trị (hoặc thiếu công cụ pkexec) khi cài đặt Docker. Vui lòng bấm Thử lại và xác nhận mật khẩu hệ thống, hoặc tự cài Docker.");
            }

            return new RedroidSetupResult(
                Success: false,
                RequiredEnvironmentSetup: true,
                Message: $"Cài đặt Docker thất bại: {FirstNonEmpty(installRes.StandardError, "Lỗi không xác định")}.",
                Detail: installRes.StandardError);
        }

        // Verify Docker daemon responds for current user; newly added 'docker' group usually requires relogin.
        var infoRes = await _commandRunner.RunAsync(
            settings.DockerBinary,
            ["info", "--format", "{{.ServerVersion}}"],
            TimeSpan.FromSeconds(10),
            cancellationToken).ConfigureAwait(false);

        if (!infoRes.IsSuccess)
        {
            if (IsPermissionDeniedError(infoRes.StandardError))
            {
                return new RedroidSetupResult(
                    Success: false,
                    RequiredEnvironmentSetup: true,
                    RequiresReloginOrRestart: true,
                    Message: "Đã cài đặt Docker thành công! Vui lòng đăng xuất và đăng nhập lại (hoặc khởi động lại máy) để tài khoản nhận quyền nhóm 'docker', sau đó bấm Mở lại.");
            }

            return await StartDockerDaemonAndWaitAsync(settings, progress, cancellationToken).ConfigureAwait(false);
        }

        return new RedroidSetupResult(Success: true, RequiredEnvironmentSetup: true, Message: "Đã cài đặt và kích hoạt Docker.");
    }

    private async Task<RedroidSetupResult> InstallDockerOnWindowsAsync(
        RedroidProviderSettings settings,
        IProgress<RedroidSetupProgress>? progress,
        CancellationToken cancellationToken)
    {
        var cacheDir = ResolveCacheDirectory();
        Directory.CreateDirectory(cacheDir);
        var installerPath = Path.Combine(cacheDir, "DockerDesktopInstaller.exe");
        var partPath = $"{installerPath}.part";

        if (!File.Exists(installerPath) || new FileInfo(installerPath).Length == 0)
        {
            try
            {
                progress?.Report(new RedroidSetupProgress(
                    RedroidSetupStage.DownloadingDocker,
                    0,
                    0,
                    null,
                    "Đang tải Docker Desktop cho Windows...",
                    _windowsDockerDesktopUrl));

                await DownloadFileWithProgressAsync(
                    _windowsDockerDesktopUrl,
                    partPath,
                    installerPath,
                    "Đang tải Docker Desktop Installer...",
                    progress,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                TryDeleteFile(partPath);
                throw;
            }
            catch (Exception ex)
            {
                TryDeleteFile(partPath);
                return new RedroidSetupResult(
                    Success: false,
                    RequiredEnvironmentSetup: true,
                    Message: $"Không thể tải Docker Desktop Installer: {ex.Message}",
                    Detail: ex.Message);
            }
        }

        progress?.Report(new RedroidSetupProgress(
            RedroidSetupStage.InstallingDocker,
            null,
            null,
            null,
            "Đang cài đặt Docker Desktop (vui lòng bấm Yes nếu hộp thoại UAC hiện lên)...",
            installerPath));

        var installRes = await _commandRunner.RunStreamingAsync(
            installerPath,
            ["install", "--quiet", "--accept-license"],
            onOutputLine: line => ReportTechnicalLine(RedroidSetupStage.InstallingDocker, "Đang cài đặt Docker Desktop...", line, progress),
            onErrorLine: line => ReportTechnicalLine(RedroidSetupStage.InstallingDocker, "Đang cài đặt Docker Desktop...", line, progress),
            timeout: DefaultInstallTimeout,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (!installRes.IsSuccess)
        {
            return new RedroidSetupResult(
                Success: false,
                RequiredEnvironmentSetup: true,
                Message: $"Không thể hoàn tất cài đặt Docker Desktop ({FirstNonEmpty(installRes.StandardError, $"mã thoát {installRes.ExitCode}")}). File bộ cài được giữ tại '{installerPath}' để không phải tải lại — vui lòng bấm Thử lại hoặc chạy thủ công.",
                Detail: installRes.StandardError);
        }

        return await StartDockerDaemonAndWaitAsync(settings, progress, cancellationToken).ConfigureAwait(false);
    }

    private async Task<RedroidSetupResult> TryFixLinuxDockerGroupPermissionAsync(
        RedroidProviderSettings settings,
        IProgress<RedroidSetupProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (!_isLinux())
        {
            return new RedroidSetupResult(
                Success: false,
                RequiredEnvironmentSetup: true,
                Message: "Không có quyền kết nối Docker daemon. Vui lòng khởi động lại Docker rồi bấm Thử lại.");
        }

        var sanitizedUser = SanitizeLinuxUsername(_currentUserName);
        if (!string.IsNullOrEmpty(sanitizedUser))
        {
            progress?.Report(new RedroidSetupProgress(
                RedroidSetupStage.StartingDockerDaemon,
                null,
                null,
                null,
                "Đang cấp quyền nhóm 'docker' cho tài khoản hiện tại...",
                $"usermod -aG docker {sanitizedUser}"));

            var addGroupRes = await _commandRunner.RunAsync(
                "pkexec",
                ["usermod", "-aG", "docker", sanitizedUser],
                TimeSpan.FromSeconds(60),
                cancellationToken).ConfigureAwait(false);

            if (!addGroupRes.IsSuccess && IsPermissionElevationDenied(addGroupRes))
            {
                return new RedroidSetupResult(
                    Success: false,
                    RequiredEnvironmentSetup: true,
                    Message: $"Tài khoản chưa có quyền truy cập Docker. Vui lòng chạy lệnh: sudo usermod -aG docker {sanitizedUser} rồi đăng xuất và đăng nhập lại.");
            }
        }

        // Recheck once; Linux session tokens don't refresh until relogin.
        var recheck = await _commandRunner.RunAsync(
            settings.DockerBinary,
            ["info", "--format", "{{.ServerVersion}}"],
            TimeSpan.FromSeconds(10),
            cancellationToken).ConfigureAwait(false);

        if (recheck.IsSuccess)
        {
            return new RedroidSetupResult(Success: true, RequiredEnvironmentSetup: true);
        }

        return new RedroidSetupResult(
            Success: false,
            RequiredEnvironmentSetup: true,
            RequiresReloginOrRestart: true,
            Message: "Đã thêm tài khoản vào nhóm 'docker'. Vui lòng đăng xuất và đăng nhập lại (hoặc khởi động lại máy) để áp dụng quyền mới, rồi bấm Mở lại.");
    }

    private async Task<RedroidSetupResult> StartDockerDaemonAndWaitAsync(
        RedroidProviderSettings settings,
        IProgress<RedroidSetupProgress>? progress,
        CancellationToken cancellationToken)
    {
        progress?.Report(new RedroidSetupProgress(
            RedroidSetupStage.StartingDockerDaemon,
            null,
            null,
            null,
            "Đang khởi động dịch vụ Docker..."));

        if (_isLinux())
        {
            var startRes = await _commandRunner.RunAsync(
                "systemctl",
                ["start", "docker"],
                TimeSpan.FromSeconds(20),
                cancellationToken).ConfigureAwait(false);

            if (!startRes.IsSuccess)
            {
                var pkStart = await _commandRunner.RunAsync(
                    "pkexec",
                    ["systemctl", "start", "docker"],
                    TimeSpan.FromSeconds(60),
                    cancellationToken).ConfigureAwait(false);

                if (!pkStart.IsSuccess)
                {
                    if (IsPermissionElevationDenied(pkStart))
                    {
                        return new RedroidSetupResult(
                            Success: false,
                            RequiredEnvironmentSetup: true,
                            Message: "Bạn đã từ chối cấp quyền khởi động Docker daemon. Hãy bấm Thử lại và xác nhận mật khẩu hệ thống, hoặc chạy: sudo systemctl start docker.");
                    }

                    return new RedroidSetupResult(
                        Success: false,
                        RequiredEnvironmentSetup: true,
                        Message: $"Không thể khởi động dịch vụ Docker: {FirstNonEmpty(pkStart.StandardError, startRes.StandardError)}.",
                        Detail: pkStart.StandardError);
                }
            }
        }
        else if (_isWindows())
        {
            var launchRes = await _commandRunner.RunAsync(
                "cmd.exe",
                ["/c", "start", "", _dockerDesktopExePath],
                TimeSpan.FromSeconds(10),
                cancellationToken).ConfigureAwait(false);

            if (!launchRes.IsSuccess)
            {
                return new RedroidSetupResult(
                    Success: false,
                    RequiredEnvironmentSetup: true,
                    Message: $"Không thể mở Docker Desktop tại '{_dockerDesktopExePath}'. Vui lòng khởi động Docker Desktop thủ công rồi bấm Thử lại.",
                    Detail: launchRes.StandardError);
            }
        }
        else
        {
            return new RedroidSetupResult(
                Success: false,
                RequiredEnvironmentSetup: true,
                Message: "Docker daemon đang dừng. Vui lòng khởi động Docker Desktop / OrbStack rồi bấm Thử lại.");
        }

        // Poll docker info until ready or timeout.
        var elapsed = TimeSpan.Zero;
        while (elapsed <= _daemonPollTimeout)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var infoRes = await _commandRunner.RunAsync(
                settings.DockerBinary,
                ["info", "--format", "{{.ServerVersion}}"],
                TimeSpan.FromSeconds(10),
                cancellationToken).ConfigureAwait(false);

            if (infoRes.IsSuccess)
            {
                return new RedroidSetupResult(Success: true, RequiredEnvironmentSetup: true, Message: "Docker đã sẵn sàng.");
            }

            if (_isLinux() && IsPermissionDeniedError(infoRes.StandardError))
            {
                return new RedroidSetupResult(
                    Success: false,
                    RequiredEnvironmentSetup: true,
                    RequiresReloginOrRestart: true,
                    Message: "Docker đã chạy nhưng tài khoản hiện tại chưa nhận quyền nhóm 'docker'. Vui lòng đăng xuất và đăng nhập lại (hoặc chạy: sudo usermod -aG docker $USER) rồi bấm Mở lại.");
            }

            var stepSec = Math.Min((int)elapsed.TotalSeconds, (int)_daemonPollTimeout.TotalSeconds);
            progress?.Report(new RedroidSetupProgress(
                RedroidSetupStage.StartingDockerDaemon,
                null,
                null,
                null,
                $"Đang chờ Docker sẵn sàng ({stepSec}s / {(int)_daemonPollTimeout.TotalSeconds}s)...",
                FirstNonEmpty(infoRes.StandardError, "docker info")));

            if (elapsed >= _daemonPollTimeout)
            {
                break;
            }

            await _delayAsync(_daemonPollInterval, cancellationToken).ConfigureAwait(false);
            elapsed += _daemonPollInterval;
        }

        return new RedroidSetupResult(
            Success: false,
            RequiredEnvironmentSetup: true,
            Message: $"Docker chưa phản hồi sau {(int)_daemonPollTimeout.TotalSeconds} giây. Vui lòng kiểm tra trạng thái Docker rồi bấm Thử lại.");
    }

    private async Task<RedroidSetupResult> EnsureLinuxBinderLoadedAsync(
        IProgress<RedroidSetupProgress>? progress,
        CancellationToken cancellationToken)
    {
        progress?.Report(new RedroidSetupProgress(
            RedroidSetupStage.ConfiguringEnvironment,
            null,
            null,
            null,
            "Đang nạp nhân hệ thống Linux (binder_linux) cho Android...",
            "modprobe binder_linux"));

        var modArgs = new[] { "binder_linux", "devices=binder,hwbinder,vndbinder" };
        var modRes = await _commandRunner.RunAsync(
            "modprobe",
            modArgs,
            TimeSpan.FromSeconds(15),
            cancellationToken).ConfigureAwait(false);

        if (!modRes.IsSuccess)
        {
            var pkArgs = new[] { "modprobe", "binder_linux", "devices=binder,hwbinder,vndbinder" };
            var pkRes = await _commandRunner.RunAsync(
                "pkexec",
                pkArgs,
                TimeSpan.FromSeconds(60),
                cancellationToken).ConfigureAwait(false);

            if (!pkRes.IsSuccess)
            {
                if (IsPermissionElevationDenied(pkRes))
                {
                    return new RedroidSetupResult(
                        Success: false,
                        RequiredEnvironmentSetup: true,
                        Message: $"Bạn đã từ chối cấp quyền nạp module nhân Linux 'binder_linux'. Hãy bấm Thử lại hoặc chạy: {BinderModprobeHint}");
                }

                return new RedroidSetupResult(
                    Success: false,
                    RequiredEnvironmentSetup: true,
                    Message: $"Không thể nạp module kernel 'binder_linux' ({FirstNonEmpty(pkRes.StandardError, modRes.StandardError)}). Hãy kiểm tra kernel hỗ trợ binder hoặc chạy: {BinderModprobeHint}",
                    Detail: pkRes.StandardError);
            }
        }

        if (!_binderExists())
        {
            return new RedroidSetupResult(
                Success: false,
                RequiredEnvironmentSetup: true,
                Message: $"Đã chạy modprobe nhưng vẫn chưa thấy /dev/binderfs hoặc /dev/binder. Hãy kiểm tra kernel Linux hỗ trợ binder rồi bấm Thử lại ({BinderModprobeHint}).");
        }

        return new RedroidSetupResult(Success: true, RequiredEnvironmentSetup: true);
    }

    private async Task<RedroidSetupResult> PullImageWithProgressAsync(
        RedroidProviderSettings settings,
        IProgress<RedroidSetupProgress>? progress,
        CancellationToken cancellationToken)
    {
        progress?.Report(new RedroidSetupProgress(
            RedroidSetupStage.PullingImage,
            Percentage: null,
            DownloadedBytes: null,
            TotalBytes: null,
            Message: "Đang kết nối Docker để tải hệ điều hành Android...",
            Detail: settings.ImageName));

        // 1. Prefer Docker Engine API NDJSON streaming for exact byte-level progress & speed.
        if (_imagePullClient is not null)
        {
            var apiResult = await _imagePullClient
                .PullImageAsync(settings.ImageName, progress, cancellationToken)
                .ConfigureAwait(false);

            if (apiResult.Success)
            {
                return new RedroidSetupResult(
                    Success: true,
                    RequiredEnvironmentSetup: true,
                    Message: FirstNonEmpty(apiResult.Message, $"Đã tải xong image Android '{settings.ImageName}'."));
            }

            if (apiResult.WasCancelled)
            {
                return new RedroidSetupResult(
                    Success: false,
                    WasCancelled: true,
                    RequiredEnvironmentSetup: true,
                    Message: "Đã hủy tải hệ điều hành Android.");
            }

            if (!apiResult.UsedFallbackNeeded)
            {
                return new RedroidSetupResult(
                    Success: false,
                    RequiredEnvironmentSetup: true,
                    Message: FirstNonEmpty(apiResult.Message, $"Không thể tải image Android '{settings.ImageName}'."),
                    Detail: apiResult.ErrorDetail);
            }

            progress?.Report(new RedroidSetupProgress(
                RedroidSetupStage.PullingImage,
                Percentage: null,
                DownloadedBytes: null,
                TotalBytes: null,
                Message: "Chuyển sang chế độ tải dự phòng qua Docker CLI...",
                Detail: settings.ImageName));
        }

        // 2. Fallback: Docker CLI (non-TTY often omits byte lines, so keep Percentage = null
        //    and run a live elapsed timer heartbeat instead of freezing at 0%).
        var parser = new DockerPullProgressParser();
        var stopwatch = Stopwatch.StartNew();
        var stateLock = new object();
        var receivedRealByteProgress = false;
        var lastLayerDetail = settings.ImageName;

        using var heartbeatCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var heartbeatTask = RunCliPullHeartbeatAsync(
            stopwatch,
            () =>
            {
                lock (stateLock)
                {
                    return (receivedRealByteProgress, lastLayerDetail);
                }
            },
            progress,
            heartbeatCts.Token);

        void HandleLine(string line)
        {
            if (!parser.TryParseLine(line, out var snap))
            {
                return;
            }

            var hasRealProgress = snap.TotalBytes > 0 || snap.CompletedLayers > 0;
            lock (stateLock)
            {
                if (!string.IsNullOrWhiteSpace(snap.Detail))
                {
                    lastLayerDetail = snap.Detail;
                }

                if (hasRealProgress)
                {
                    receivedRealByteProgress = true;
                }
            }

            if (hasRealProgress)
            {
                progress?.Report(new RedroidSetupProgress(
                    RedroidSetupStage.PullingImage,
                    snap.Percentage,
                    snap.DownloadedBytes > 0 ? snap.DownloadedBytes : null,
                    snap.TotalBytes > 0 ? snap.TotalBytes : null,
                    snap.Message,
                    snap.Detail,
                    Elapsed: stopwatch.Elapsed));
            }
            else
            {
                var elapsed = stopwatch.Elapsed;
                progress?.Report(new RedroidSetupProgress(
                    RedroidSetupStage.PullingImage,
                    Percentage: null,
                    DownloadedBytes: null,
                    TotalBytes: null,
                    Message: FormatCliFallbackMessage(elapsed),
                    Detail: snap.Detail,
                    Elapsed: elapsed));
            }
        }

        ExternalCommandResult pullRes;
        try
        {
            pullRes = await _commandRunner.RunStreamingAsync(
                settings.DockerBinary,
                ["pull", settings.ImageName],
                onOutputLine: HandleLine,
                onErrorLine: HandleLine,
                timeout: DefaultPullTimeout,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            heartbeatCts.Cancel();
            try
            {
                await heartbeatTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        if (!pullRes.IsSuccess)
        {
            return new RedroidSetupResult(
                Success: false,
                RequiredEnvironmentSetup: true,
                Message: $"Không thể tải image Android '{settings.ImageName}': {FirstNonEmpty(pullRes.StandardError, "Lỗi không xác định")}.",
                Detail: pullRes.StandardError);
        }

        var finalSnap = parser.GetSnapshot();
        progress?.Report(new RedroidSetupProgress(
            RedroidSetupStage.PullingImage,
            100,
            finalSnap.TotalBytes > 0 ? finalSnap.TotalBytes : null,
            finalSnap.TotalBytes > 0 ? finalSnap.TotalBytes : null,
            $"Đã tải xong image Android '{settings.ImageName}'.",
            finalSnap.Detail,
            Elapsed: stopwatch.Elapsed));

        return new RedroidSetupResult(Success: true, RequiredEnvironmentSetup: true);
    }

    private async Task RunCliPullHeartbeatAsync(
        Stopwatch stopwatch,
        Func<(bool HasRealProgress, string LastDetail)> stateReader,
        IProgress<RedroidSetupProgress>? progress,
        CancellationToken heartbeatToken)
    {
        if (progress is null || _cliPullHeartbeatInterval <= TimeSpan.Zero)
        {
            return;
        }

        while (!heartbeatToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(_cliPullHeartbeatInterval, heartbeatToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            var (hasRealProgress, detail) = stateReader();
            if (hasRealProgress)
            {
                break;
            }

            var elapsed = stopwatch.Elapsed;
            progress.Report(new RedroidSetupProgress(
                RedroidSetupStage.PullingImage,
                Percentage: null,
                DownloadedBytes: null,
                TotalBytes: null,
                Message: FormatCliFallbackMessage(elapsed),
                Detail: detail,
                Elapsed: elapsed));
        }
    }

    private static string FormatCliFallbackMessage(TimeSpan elapsed) =>
        $"Đang tải hệ điều hành Android... (đã chạy {FormatElapsed(elapsed)} — tốc độ phụ thuộc kết nối mạng)";

    private static string FormatElapsed(TimeSpan elapsed) =>
        elapsed.TotalHours >= 1
            ? $"{(int)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}"
            : $"{elapsed.Minutes:00}:{elapsed.Seconds:00}";

    private async Task DownloadFileWithProgressAsync(
        string url,
        string partPath,
        string finalPath,
        string label,
        IProgress<RedroidSetupProgress>? progress,
        CancellationToken cancellationToken)
    {
        using var response = await _httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength;
        long received = 0;

        await using (var remote = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
        await using (var file = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        {
            var buffer = new byte[81920];
            while (true)
            {
                var read = await remote.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                received += read;
                double? pct = totalBytes is > 0
                    ? Math.Clamp(received * 100d / totalBytes.Value, 0d, 100d)
                    : null;
                progress?.Report(new RedroidSetupProgress(
                    RedroidSetupStage.DownloadingDocker,
                    pct,
                    received,
                    totalBytes,
                    label,
                    totalBytes is > 0 ? $"{FormatMb(received)} / {FormatMb(totalBytes.Value)} MB" : $"{FormatMb(received)} MB"));
            }

            await file.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        if (totalBytes is > 0 && received != totalBytes.Value)
        {
            throw new IOException($"Tải xuống chưa đầy đủ: kỳ vọng {totalBytes.Value} bytes, nhận được {received} bytes.");
        }

        File.Move(partPath, finalPath, overwrite: true);
    }

    private string ResolveCacheDirectory()
    {
        if (!string.IsNullOrWhiteSpace(_cacheDirectoryOverride))
        {
            return _cacheDirectoryOverride;
        }

        if (_storagePathProvider is not null && !string.IsNullOrWhiteSpace(_storagePathProvider.ProfilesRootDirectory))
        {
            return Path.Combine(_storagePathProvider.ProfilesRootDirectory, ".downloads", "docker");
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "ManagerProfile", "downloads", "docker");
    }

    private static string ResolveDefaultDockerDesktopExePath()
    {
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (string.IsNullOrWhiteSpace(programFiles))
        {
            programFiles = @"C:\Program Files";
        }

        return Path.Combine(programFiles, "Docker", "Docker", "Docker Desktop.exe");
    }

    private static bool DefaultIsDirectoryWritable(string directoryPath)
    {
        try
        {
            Directory.CreateDirectory(directoryPath);
            var probeFile = Path.Combine(directoryPath, $".mp-write-check-{Guid.NewGuid():N}");
            File.WriteAllText(probeFile, "ok");
            File.Delete(probeFile);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void ReportTechnicalLine(
        RedroidSetupStage stage,
        string message,
        string line,
        IProgress<RedroidSetupProgress>? progress)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return;
        }

        progress?.Report(new RedroidSetupProgress(stage, null, null, null, message, line.Trim()));
    }

    private static void ReportTerminal(IProgress<RedroidSetupProgress>? progress, RedroidSetupResult result)
    {
        if (result.WasCancelled)
        {
            progress?.Report(new RedroidSetupProgress(
                RedroidSetupStage.Cancelled,
                null,
                null,
                null,
                result.Message));
        }
        else if (!result.Success)
        {
            progress?.Report(new RedroidSetupProgress(
                RedroidSetupStage.Failed,
                null,
                null,
                null,
                result.Message,
                result.Detail ?? string.Empty));
        }
    }

    private static bool IsPermissionDeniedError(string? stderr) =>
        !string.IsNullOrWhiteSpace(stderr) &&
        (stderr.Contains("permission denied", StringComparison.OrdinalIgnoreCase) ||
         stderr.Contains("Got permission denied", StringComparison.OrdinalIgnoreCase));

    private static bool IsPermissionElevationDenied(ExternalCommandResult result) =>
        result.ExitCode is 126 or 127 ||
        result.StandardError.Contains("dismissed", StringComparison.OrdinalIgnoreCase) ||
        result.StandardError.Contains("not authorized", StringComparison.OrdinalIgnoreCase) ||
        result.StandardError.Contains("pkexec", StringComparison.OrdinalIgnoreCase);

    private static string SanitizeLinuxUsername(string? username)
    {
        if (string.IsNullOrWhiteSpace(username))
        {
            return string.Empty;
        }

        var trimmed = username.Trim();
        return LinuxUsernameRegex().IsMatch(trimmed) ? trimmed : string.Empty;
    }

    private static string FirstNonEmpty(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) ? a.Trim() : (b?.Trim() ?? string.Empty);

    private static string FormatMb(long bytes) =>
        (bytes / 1_048_576d).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }

    [GeneratedRegex(@"^[a-zA-Z0-9._-]+$")]
    private static partial Regex LinuxUsernameRegex();
}
