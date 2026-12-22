namespace ManagerProfile.Platform.Browsers;

public sealed class SystemFileSystemProbe : IFileSystemProbe
{
    public bool FileExists(string path) => !string.IsNullOrWhiteSpace(path) && File.Exists(path);

    public bool DirectoryExists(string path) => !string.IsNullOrWhiteSpace(path) && Directory.Exists(path);

    public bool IsExecutable(string path)
    {
        if (!FileExists(path))
        {
            return false;
        }

        if (OperatingSystem.IsWindows())
        {
            return true;
        }

        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            try
            {
                var mode = File.GetUnixFileMode(path);
                const UnixFileMode executeBits = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
                return (mode & executeBits) != 0;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                return false;
            }
        }

        return true;
    }

    public void EnsureExecutable(string path)
    {
        if (!FileExists(path))
        {
            return;
        }

        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            var mode = File.GetUnixFileMode(path);
            var desired = mode | UnixFileMode.UserRead | UnixFileMode.UserExecute;
            if (desired != mode)
            {
                File.SetUnixFileMode(path, desired);
            }
        }
    }

    public void ApplyUnixPermissions(string path, int mode)
    {
        if (!FileExists(path))
        {
            return;
        }

        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            var permissions = (UnixFileMode)(mode & 0x1FF);
            if (permissions != UnixFileMode.None)
            {
                File.SetUnixFileMode(path, permissions);
            }
        }
    }

    public string? GetEnvironmentVariable(string name) => Environment.GetEnvironmentVariable(name);

    public string? GetHomeDirectory()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return string.IsNullOrWhiteSpace(profile) ? null : profile;
    }

    public IReadOnlyList<string> GetPathDirectories()
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
        {
            return [];
        }

        return pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }
}
