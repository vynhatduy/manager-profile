namespace ManagerProfile.Infrastructure.Storage;

public sealed class ProfileStorageOptions
{
    public string ProfilesRootDirectory { get; }

    public ProfileStorageOptions(string? profilesRootDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(profilesRootDirectory))
        {
            var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(baseDir))
            {
                baseDir = AppContext.BaseDirectory;
            }

            ProfilesRootDirectory = Path.GetFullPath(Path.Combine(baseDir, "ManagerProfile", "profiles"));
        }
        else
        {
            ProfilesRootDirectory = Path.GetFullPath(profilesRootDirectory);
        }
    }
}
