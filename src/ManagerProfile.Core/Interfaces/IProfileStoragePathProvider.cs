namespace ManagerProfile.Core.Interfaces;

public interface IProfileStoragePathProvider
{
    const string ProfilesRootSettingKey = "storage.profiles_root";
    const string ProfilesRootConfiguredSettingKey = "app.profiles_root_configured";
    const string LegacyProfilesDirSettingKey = "storage.profiles_dir";

    event EventHandler<string>? ProfilesRootChanged;

    string ProfilesRootDirectory { get; }

    void UpdateProfilesRoot(string newRootDirectory);
}
