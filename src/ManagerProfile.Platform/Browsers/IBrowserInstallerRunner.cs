using System.ComponentModel;
using System.Diagnostics;
using ManagerProfile.Core.Enums;

namespace ManagerProfile.Platform.Browsers;

public enum BrowserInstallerStatus
{
    Succeeded = 0,
    UserCancelledUac = 1,
    Failed = 2,
    TimedOut = 3,
    UnsupportedPlatform = 4,
}

public sealed record BrowserInstallerRunResult(
    BrowserInstallerStatus Status,
    int? ExitCode = null,
    string? ErrorMessage = null);

public interface IBrowserInstallerRunner
{
    Task<BrowserInstallerRunResult> RunInstallerAsync(
        string installerPath,
        BrowserEngineType engineType,
        TimeSpan timeout,
        CancellationToken cancellationToken = default);
}

public sealed class SystemBrowserInstallerRunner : IBrowserInstallerRunner
{
    public const int Win32ErrorCancelled = 1223;
    public const int Win32ErrorElevationRequired = 740;

    public static readonly SystemBrowserInstallerRunner Instance = new();

    public async Task<BrowserInstallerRunResult> RunInstallerAsync(
        string installerPath,
        BrowserEngineType engineType,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new BrowserInstallerRunResult(
                BrowserInstallerStatus.UnsupportedPlatform,
                ErrorMessage: "Tự động chạy bộ cài chỉ được hỗ trợ trên Windows.");
        }

        if (string.IsNullOrWhiteSpace(installerPath) || !File.Exists(installerPath))
        {
            return new BrowserInstallerRunResult(
                BrowserInstallerStatus.Failed,
                ErrorMessage: $"Không tìm thấy file bộ cài: '{installerPath}'.");
        }

        var fullPath = Path.GetFullPath(installerPath);
        var ext = Path.GetExtension(fullPath);
        if (!string.Equals(ext, ".exe", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(ext, ".msi", StringComparison.OrdinalIgnoreCase))
        {
            return new BrowserInstallerRunResult(
                BrowserInstallerStatus.Failed,
                ErrorMessage: $"Định dạng bộ cài không được hỗ trợ: '{ext}'.");
        }

        var (fileName, arguments) = BuildLaunchSpec(fullPath, ext, engineType);
        var workingDir = Path.GetDirectoryName(fullPath) ?? AppContext.BaseDirectory;

        Process? process = null;
        try
        {
            process = TryStartProcess(fileName, arguments, workingDir, elevate: false, out var startError);
            if (process is null && startError is { NativeErrorCode: Win32ErrorElevationRequired })
            {
                process = TryStartProcess(fileName, arguments, workingDir, elevate: true, out startError);
            }

            if (process is null)
            {
                if (startError is { NativeErrorCode: Win32ErrorCancelled })
                {
                    return new BrowserInstallerRunResult(
                        BrowserInstallerStatus.UserCancelledUac,
                        ErrorMessage: "Người dùng đã hủy hộp thoại cấp quyền Administrator (UAC).");
                }

                return new BrowserInstallerRunResult(
                    BrowserInstallerStatus.Failed,
                    ErrorMessage: startError?.Message ?? "Không thể khởi chạy tiến trình bộ cài.");
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            if (timeout > TimeSpan.Zero)
            {
                timeoutCts.CancelAfter(timeout);
            }

            try
            {
                await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    TryTerminate(process);
                    throw;
                }

                return new BrowserInstallerRunResult(
                    BrowserInstallerStatus.TimedOut,
                    ErrorMessage: $"Bộ cài chưa thoát sau {timeout.TotalMinutes:0.#} phút.");
            }

            return process.ExitCode == 0
                ? new BrowserInstallerRunResult(BrowserInstallerStatus.Succeeded, ExitCode: 0)
                : new BrowserInstallerRunResult(
                    BrowserInstallerStatus.Failed,
                    ExitCode: process.ExitCode,
                    ErrorMessage: $"Bộ cài thoát với mã lỗi {process.ExitCode}.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == Win32ErrorCancelled)
        {
            return new BrowserInstallerRunResult(
                BrowserInstallerStatus.UserCancelledUac,
                ErrorMessage: "Người dùng đã hủy hộp thoại cấp quyền Administrator (UAC).");
        }
        catch (Exception ex)
        {
            return new BrowserInstallerRunResult(
                BrowserInstallerStatus.Failed,
                ErrorMessage: ex.Message);
        }
        finally
        {
            process?.Dispose();
        }
    }

    internal static (string FileName, string Arguments) BuildLaunchSpec(
        string installerFullPath,
        string extension,
        BrowserEngineType engineType)
    {
        if (string.Equals(extension, ".msi", StringComparison.OrdinalIgnoreCase))
        {
            var sanitizedPath = installerFullPath.Replace("\"", string.Empty, StringComparison.Ordinal);
            return ("msiexec.exe", $"/i \"{sanitizedPath}\" /passive /norestart");
        }

        // Google Chrome, Microsoft Edge, and Brave official installers use Omaha/Update bootstrappers
        // supporting silent install. Cốc Cốc runs its standard minimal progress UI so unrecognized flags
        // can never cause an immediate exit.
        var exeArgs = engineType switch
        {
            BrowserEngineType.Chrome => "/silent /install",
            BrowserEngineType.Edge => "/silent /install",
            BrowserEngineType.Brave => "/silent /install",
            _ => string.Empty,
        };

        return (installerFullPath, exeArgs);
    }

    private static Process? TryStartProcess(
        string fileName,
        string arguments,
        string workingDirectory,
        bool elevate,
        out Win32Exception? win32Error)
    {
        win32Error = null;
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            WorkingDirectory = workingDirectory,
            UseShellExecute = true,
        };

        if (elevate)
        {
            psi.Verb = "runas";
        }

        try
        {
            return Process.Start(psi);
        }
        catch (Win32Exception ex)
        {
            win32Error = ex;
            return null;
        }
    }

    private static void TryTerminate(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Best-effort cleanup on cancellation.
        }
    }
}
