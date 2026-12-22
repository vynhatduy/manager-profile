using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Interfaces;

public interface IProfileStorageService
{
    string ProfilesRootDirectory { get; }
    string GetUserDataDirectory(Guid profileId, BrowserEngineType engineType);
    Task<string> CreateUserDataDirectoryAsync(Guid profileId, BrowserEngineType engineType, CancellationToken cancellationToken = default);
    Task<string> CloneUserDataDirectoryAsync(
        Guid sourceProfileId,
        BrowserEngineType sourceEngineType,
        Guid targetProfileId,
        BrowserEngineType targetEngineType,
        bool overwrite = false,
        CancellationToken cancellationToken = default);
    Task<bool> DeleteUserDataDirectoryAsync(
        Guid profileId,
        BrowserEngineType? engineType = null,
        CancellationToken cancellationToken = default);

    Task<int> ImportCookiesAsync(
        Guid profileId,
        BrowserEngineType engineType,
        string sourceFilePath,
        CookieFormat format,
        CancellationToken cancellationToken = default);
    Task<IReadOnlyList<BrowserCookie>> LoadCookiesAsync(
        Guid profileId,
        BrowserEngineType engineType,
        CancellationToken cancellationToken = default);
    Task<int> ExportCookiesAsync(
        Guid profileId,
        BrowserEngineType engineType,
        string destinationFilePath,
        CookieFormat format,
        CancellationToken cancellationToken = default);

    Task<int> ImportBookmarksAsync(
        Guid profileId,
        BrowserEngineType engineType,
        string sourceFilePath,
        CancellationToken cancellationToken = default);
    Task<BookmarkDocument> LoadBookmarksAsync(
        Guid profileId,
        BrowserEngineType engineType,
        CancellationToken cancellationToken = default);
    Task ExportBookmarksAsync(
        Guid profileId,
        BrowserEngineType engineType,
        string destinationFilePath,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Guid>> GetProfileExtensionIdsAsync(Guid profileId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<BrowserExtension>> GetProfileExtensionsAsync(Guid profileId, CancellationToken cancellationToken = default);
    Task SetProfileExtensionsAsync(Guid profileId, IEnumerable<Guid> extensionIds, CancellationToken cancellationToken = default);
    Task AddProfileExtensionAsync(Guid profileId, Guid extensionId, CancellationToken cancellationToken = default);
    Task<bool> RemoveProfileExtensionAsync(Guid profileId, Guid extensionId, CancellationToken cancellationToken = default);
}
