namespace ManagerProfile.Platform.Browsers;

public interface IFileSystemProbe
{
    bool FileExists(string path);
    bool DirectoryExists(string path);
    bool IsExecutable(string path);
    void EnsureExecutable(string path);
    void ApplyUnixPermissions(string path, int mode);
    string? GetEnvironmentVariable(string name);
    string? GetHomeDirectory();
    IReadOnlyList<string> GetPathDirectories();
}
