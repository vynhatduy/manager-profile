using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ManagerProfile.Infrastructure.Updates;

/// <summary>
/// Platform and process abstraction used by <see cref="GitHubAppUpdateService"/>
/// so asset selection, writability checks, and updater launch remain 100% unit-testable offline.
/// </summary>
public interface IAppUpdateEnvironmentProbe
{
    bool IsWindows { get; }
    bool IsLinux { get; }
    string Architecture { get; }
    string BaseDirectory { get; }
    int CurrentProcessId { get; }

    string? GetEnvironmentVariable(string name);
    bool FileExists(string path);
    bool IsDirectoryWritable(string directoryPath);
    void MakeExecutable(string filePath);
    bool StartDetachedProcess(string fileName, IReadOnlyList<string> arguments, bool useShellExecute);
}

public sealed class SystemAppUpdateEnvironmentProbe : IAppUpdateEnvironmentProbe
{
    public bool IsWindows => OperatingSystem.IsWindows();
    public bool IsLinux => OperatingSystem.IsLinux();

    public string Architecture =>
        RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.Arm64
            ? "arm64"
            : "x64";

    public string BaseDirectory => AppContext.BaseDirectory;
    public int CurrentProcessId => Environment.ProcessId;

    public string? GetEnvironmentVariable(string name) =>
        Environment.GetEnvironmentVariable(name);

    public bool FileExists(string path) =>
        !string.IsNullOrWhiteSpace(path) && File.Exists(path);

    public bool IsDirectoryWritable(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            return false;
        }

        try
        {
            var full = Path.GetFullPath(directoryPath);
            if (!Directory.Exists(full))
            {
                return false;
            }

            var probePath = Path.Combine(full, $".mp-update-probe-{Guid.NewGuid():N}");
            using (var fs = new FileStream(probePath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.WriteByte(0x01);
            }

            File.Delete(probePath);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void MakeExecutable(string filePath)
    {
        if (OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return;
        }

        try
        {
            var current = File.GetUnixFileMode(filePath);
            File.SetUnixFileMode(
                filePath,
                current | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
        }
        catch
        {
            // Ignore when filesystem does not support POSIX permissions.
        }
    }

    public bool StartDetachedProcess(string fileName, IReadOnlyList<string> arguments, bool useShellExecute)
    {
        try
        {
            var info = new ProcessStartInfo
            {
                FileName = fileName,
                UseShellExecute = useShellExecute,
                CreateNoWindow = !useShellExecute,
            };

            if (!useShellExecute)
            {
                info.RedirectStandardInput = false;
                info.RedirectStandardOutput = false;
                info.RedirectStandardError = false;
                info.WorkingDirectory = Path.GetDirectoryName(fileName) is { Length: > 0 } dir && Directory.Exists(dir)
                    ? dir
                    : Environment.CurrentDirectory;
            }

            foreach (var arg in arguments)
            {
                info.ArgumentList.Add(arg);
            }

            return Process.Start(info) is not null;
        }
        catch
        {
            return false;
        }
    }
}
