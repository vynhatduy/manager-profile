using System.Text;
using System.Text.Json;
using ManagerProfile.Core.Browsers;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Infrastructure.Storage;

public sealed class ProfileStorageService : IProfileStorageService
{
    private const string CookiesRelativePath = "ManagerProfile/cookies.json";
    private const string BookmarksRelativePath = "Default/Bookmarks";

    public static readonly HashSet<string> ExcludedDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Cache",
        "Code Cache",
        "GPUCache",
        "GrShaderCache",
    };

    public static readonly HashSet<string> ExcludedFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "SingletonLock",
        "SingletonSocket",
        "SingletonCookie",
    };

    private readonly IProfileStoragePathProvider _pathProvider;
    private readonly IProfileRepository _profileRepository;
    private readonly IExtensionRepository _extensionRepository;

    public ProfileStorageService(
        ProfileStorageOptions options,
        IProfileRepository profileRepository,
        IExtensionRepository extensionRepository)
        : this(new ProfileStoragePathProvider(options?.ProfilesRootDirectory), profileRepository, extensionRepository)
    {
        ArgumentNullException.ThrowIfNull(options);
    }

    public ProfileStorageService(
        IProfileStoragePathProvider pathProvider,
        IProfileRepository profileRepository,
        IExtensionRepository extensionRepository)
    {
        ArgumentNullException.ThrowIfNull(pathProvider);
        ArgumentNullException.ThrowIfNull(profileRepository);
        ArgumentNullException.ThrowIfNull(extensionRepository);

        _pathProvider = pathProvider;
        _profileRepository = profileRepository;
        _extensionRepository = extensionRepository;
    }

    public string ProfilesRootDirectory => _pathProvider.ProfilesRootDirectory;

    public string GetUserDataDirectory(Guid profileId, BrowserEngineType engineType)
    {
        EnsureValidProfileIdAndEngine(profileId, engineType);
        var engineFolder = engineType.ToString().ToLowerInvariant();
        var path = Path.GetFullPath(Path.Combine(ProfilesRootDirectory, profileId.ToString("D"), engineFolder));

        if (!CorePathSafety.IsPathInsideDirectory(path, ProfilesRootDirectory))
        {
            throw new InvalidOperationException($"Resolved user-data-dir escapes profiles root: '{path}'.");
        }

        return path;
    }

    public Task<string> CreateUserDataDirectoryAsync(Guid profileId, BrowserEngineType engineType, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var dir = GetUserDataDirectory(profileId, engineType);
        Directory.CreateDirectory(dir);
        Directory.CreateDirectory(Path.Combine(dir, "Default"));
        return Task.FromResult(dir);
    }

    public async Task<string> CloneUserDataDirectoryAsync(
        Guid sourceProfileId,
        BrowserEngineType sourceEngineType,
        Guid targetProfileId,
        BrowserEngineType targetEngineType,
        bool overwrite = false,
        CancellationToken cancellationToken = default)
    {
        var sourceDir = GetUserDataDirectory(sourceProfileId, sourceEngineType);
        var targetDir = GetUserDataDirectory(targetProfileId, targetEngineType);

        if (string.Equals(sourceDir, targetDir, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Cannot clone a profile directory onto itself.");
        }

        if (!Directory.Exists(sourceDir))
        {
            throw new DirectoryNotFoundException($"Source profile directory does not exist: '{sourceDir}'.");
        }

        if (Directory.Exists(targetDir))
        {
            if (!overwrite)
            {
                throw new InvalidOperationException($"Target profile directory already exists: '{targetDir}'.");
            }

            DeleteDirectorySafely(targetDir);
        }

        var stagingDir = Path.GetFullPath(Path.Combine(ProfilesRootDirectory, ".tmp", $"clone-{Guid.NewGuid():N}"));
        Directory.CreateDirectory(stagingDir);

        try
        {
            await CopyDirectoryFilteredAsync(sourceDir, sourceDir, stagingDir, cancellationToken).ConfigureAwait(false);
            var targetParent = Path.GetDirectoryName(targetDir)!;
            Directory.CreateDirectory(targetParent);
            Directory.Move(stagingDir, targetDir);
            return targetDir;
        }
        catch
        {
            TryDeleteDirectory(stagingDir);
            throw;
        }
        finally
        {
            TryDeleteEmptyDirectory(Path.Combine(ProfilesRootDirectory, ".tmp"));
        }
    }

    public Task<bool> DeleteUserDataDirectoryAsync(
        Guid profileId,
        BrowserEngineType? engineType = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (profileId == Guid.Empty)
        {
            throw new ArgumentException("ProfileId cannot be empty.", nameof(profileId));
        }

        var deletedAny = false;
        var enginesToDelete = engineType.HasValue
            ? [engineType.Value]
            : Enum.GetValues<BrowserEngineType>();

        foreach (var engine in enginesToDelete)
        {
            var dir = GetUserDataDirectory(profileId, engine);
            if (Directory.Exists(dir))
            {
                DeleteDirectorySafely(dir);
                deletedAny = true;
            }
        }

        // Remove the profile container directory if now empty.
        try
        {
            var profileRoot = Path.GetFullPath(Path.Combine(ProfilesRootDirectory, profileId.ToString("D")));
            if (CorePathSafety.IsPathInsideDirectory(profileRoot, ProfilesRootDirectory) &&
                Directory.Exists(profileRoot) &&
                Directory.EnumerateFileSystemEntries(profileRoot).FirstOrDefault() is null)
            {
                Directory.Delete(profileRoot, recursive: false);
            }
        }
        catch
        {
        }

        return Task.FromResult(deletedAny);
    }

    public async Task<int> ImportCookiesAsync(
        Guid profileId,
        BrowserEngineType engineType,
        string sourceFilePath,
        CookieFormat format,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFilePath);
        if (!File.Exists(sourceFilePath))
        {
            throw new FileNotFoundException($"Cookie source file not found: '{sourceFilePath}'.", sourceFilePath);
        }

        var content = await File.ReadAllTextAsync(sourceFilePath, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
        var cookies = CookieSerializer.Deserialize(content, format);

        var dir = await CreateUserDataDirectoryAsync(profileId, engineType, cancellationToken).ConfigureAwait(false);
        var targetPath = ResolveInsideProfile(dir, CookiesRelativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);

        var json = CookieSerializer.Serialize(cookies, CookieFormat.Json);
        await File.WriteAllTextAsync(targetPath, json, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
        return cookies.Count;
    }

    public async Task<IReadOnlyList<BrowserCookie>> LoadCookiesAsync(
        Guid profileId,
        BrowserEngineType engineType,
        CancellationToken cancellationToken = default)
    {
        var dir = GetUserDataDirectory(profileId, engineType);
        var cookiePath = ResolveInsideProfile(dir, CookiesRelativePath);
        if (!File.Exists(cookiePath))
        {
            return [];
        }

        var content = await File.ReadAllTextAsync(cookiePath, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
        return CookieSerializer.Deserialize(content, CookieFormat.Json);
    }

    public async Task<int> ExportCookiesAsync(
        Guid profileId,
        BrowserEngineType engineType,
        string destinationFilePath,
        CookieFormat format,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationFilePath);
        var cookies = await LoadCookiesAsync(profileId, engineType, cancellationToken).ConfigureAwait(false);
        var serialized = CookieSerializer.Serialize(cookies, format);

        var fullDest = Path.GetFullPath(destinationFilePath);
        var parentDir = Path.GetDirectoryName(fullDest);
        if (!string.IsNullOrEmpty(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        await File.WriteAllTextAsync(fullDest, serialized, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
        return cookies.Count;
    }

    public async Task<int> ImportBookmarksAsync(
        Guid profileId,
        BrowserEngineType engineType,
        string sourceFilePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFilePath);
        if (!File.Exists(sourceFilePath))
        {
            throw new FileNotFoundException($"Bookmarks source file not found: '{sourceFilePath}'.", sourceFilePath);
        }

        var content = await File.ReadAllTextAsync(sourceFilePath, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
        var document = BookmarkSerializer.DeserializeChromiumJson(content);

        var dir = await CreateUserDataDirectoryAsync(profileId, engineType, cancellationToken).ConfigureAwait(false);
        var targetPath = ResolveInsideProfile(dir, BookmarksRelativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);

        var normalizedJson = BookmarkSerializer.SerializeChromiumJson(document);
        await File.WriteAllTextAsync(targetPath, normalizedJson, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
        return BookmarkSerializer.CountUrls(document);
    }

    public async Task<BookmarkDocument> LoadBookmarksAsync(
        Guid profileId,
        BrowserEngineType engineType,
        CancellationToken cancellationToken = default)
    {
        var dir = GetUserDataDirectory(profileId, engineType);
        var bookmarkPath = ResolveInsideProfile(dir, BookmarksRelativePath);
        if (!File.Exists(bookmarkPath))
        {
            return new BookmarkDocument();
        }

        var content = await File.ReadAllTextAsync(bookmarkPath, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
        return BookmarkSerializer.DeserializeChromiumJson(content);
    }

    public async Task ExportBookmarksAsync(
        Guid profileId,
        BrowserEngineType engineType,
        string destinationFilePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationFilePath);
        var dir = GetUserDataDirectory(profileId, engineType);
        var bookmarkPath = ResolveInsideProfile(dir, BookmarksRelativePath);
        if (!File.Exists(bookmarkPath))
        {
            throw new FileNotFoundException($"Profile does not have a Bookmarks file: '{bookmarkPath}'.", bookmarkPath);
        }

        var document = await LoadBookmarksAsync(profileId, engineType, cancellationToken).ConfigureAwait(false);
        var json = BookmarkSerializer.SerializeChromiumJson(document);

        var fullDest = Path.GetFullPath(destinationFilePath);
        var parentDir = Path.GetDirectoryName(fullDest);
        if (!string.IsNullOrEmpty(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        await File.WriteAllTextAsync(fullDest, json, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<Guid>> GetProfileExtensionIdsAsync(Guid profileId, CancellationToken cancellationToken = default)
    {
        var profile = await RequireProfileAsync(profileId, cancellationToken).ConfigureAwait(false);
        return ParseExtensionIds(profile.ExtensionIdsJson);
    }

    public async Task<IReadOnlyList<BrowserExtension>> GetProfileExtensionsAsync(Guid profileId, CancellationToken cancellationToken = default)
    {
        var ids = await GetProfileExtensionIdsAsync(profileId, cancellationToken).ConfigureAwait(false);
        if (ids.Count == 0)
        {
            return [];
        }

        var allExtensions = await _extensionRepository.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var lookup = allExtensions.ToDictionary(e => e.Id);
        var resolved = new List<BrowserExtension>();

        foreach (var id in ids)
        {
            if (lookup.TryGetValue(id, out var ext))
            {
                resolved.Add(ext);
            }
        }

        return resolved;
    }

    public async Task SetProfileExtensionsAsync(Guid profileId, IEnumerable<Guid> extensionIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(extensionIds);
        var profile = await RequireProfileAsync(profileId, cancellationToken).ConfigureAwait(false);
        var distinctIds = extensionIds.Distinct().ToArray();

        foreach (var extId in distinctIds)
        {
            var exists = await _extensionRepository.GetByIdAsync(extId, cancellationToken).ConfigureAwait(false);
            if (exists is null)
            {
                throw new InvalidOperationException($"Extension '{extId}' does not exist.");
            }
        }

        profile.ExtensionIdsJson = JsonSerializer.Serialize(distinctIds);
        await _profileRepository.UpdateAsync(profile, cancellationToken).ConfigureAwait(false);
    }

    public async Task AddProfileExtensionAsync(Guid profileId, Guid extensionId, CancellationToken cancellationToken = default)
    {
        var current = (await GetProfileExtensionIdsAsync(profileId, cancellationToken).ConfigureAwait(false)).ToList();
        if (!current.Contains(extensionId))
        {
            current.Add(extensionId);
            await SetProfileExtensionsAsync(profileId, current, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<bool> RemoveProfileExtensionAsync(Guid profileId, Guid extensionId, CancellationToken cancellationToken = default)
    {
        var profile = await RequireProfileAsync(profileId, cancellationToken).ConfigureAwait(false);
        var current = ParseExtensionIds(profile.ExtensionIdsJson).ToList();
        if (!current.Remove(extensionId))
        {
            return false;
        }

        profile.ExtensionIdsJson = JsonSerializer.Serialize(current);
        await _profileRepository.UpdateAsync(profile, cancellationToken).ConfigureAwait(false);
        return true;
    }

    private async Task CopyDirectoryFilteredAsync(
        string rootSourceDir,
        string currentSourceDir,
        string currentDestDir,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(currentDestDir);

        foreach (var entryPath in Directory.EnumerateFileSystemEntries(currentSourceDir))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = Path.GetFileName(entryPath);

            // Check excluded names before touching filesystem metadata so dangling lock symlinks are skipped safely.
            if (ExcludedFileNames.Contains(name))
            {
                continue;
            }

            var fileInfo = new FileInfo(entryPath);
            if (fileInfo.LinkTarget is not null)
            {
                if (!IsSymlinkTargetInsideRoot(currentSourceDir, fileInfo.LinkTarget, rootSourceDir))
                {
                    continue;
                }

                // Skip broken internal symlinks gracefully rather than failing the clone.
                if (!File.Exists(entryPath) && !Directory.Exists(entryPath))
                {
                    continue;
                }
            }

            var attrs = File.GetAttributes(entryPath);

            if ((attrs & FileAttributes.Directory) != 0)
            {
                if (ExcludedDirectoryNames.Contains(name))
                {
                    continue;
                }

                await CopyDirectoryFilteredAsync(rootSourceDir, entryPath, Path.Combine(currentDestDir, name), cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                var destFilePath = Path.Combine(currentDestDir, name);
                await using var sourceStream = new FileStream(entryPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 81920, useAsync: true);
                await using var destStream = new FileStream(destFilePath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                await sourceStream.CopyToAsync(destStream, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static bool IsSymlinkTargetInsideRoot(string parentDir, string linkTarget, string rootSourceDir)
    {
        if (Path.IsPathRooted(linkTarget))
        {
            return CorePathSafety.IsPathInsideDirectory(linkTarget, rootSourceDir);
        }

        var resolved = Path.GetFullPath(Path.Combine(parentDir, linkTarget));
        return CorePathSafety.IsPathInsideDirectory(resolved, rootSourceDir);
    }

    private void DeleteDirectorySafely(string directory)
    {
        var fullDir = Path.GetFullPath(directory);
        if (!CorePathSafety.IsPathInsideDirectory(fullDir, ProfilesRootDirectory))
        {
            throw new InvalidOperationException($"Refusing to delete directory outside profiles root: '{fullDir}'.");
        }

        Directory.Delete(fullDir, recursive: true);
    }

    private static string ResolveInsideProfile(string profileDir, string relativePath)
    {
        var normalized = relativePath.Replace('/', Path.DirectorySeparatorChar);
        var fullPath = Path.GetFullPath(Path.Combine(profileDir, normalized));
        if (!CorePathSafety.IsPathInsideDirectory(fullPath, profileDir))
        {
            throw new InvalidOperationException($"Path escapes profile directory: '{relativePath}'.");
        }

        return fullPath;
    }

    private async Task<Profile> RequireProfileAsync(Guid profileId, CancellationToken cancellationToken)
    {
        var profile = await _profileRepository.GetByIdAsync(profileId, cancellationToken).ConfigureAwait(false);
        return profile ?? throw new InvalidOperationException($"Profile '{profileId}' does not exist.");
    }

    private static IReadOnlyList<Guid> ParseExtensionIds(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<Guid>>(json) ?? [];
        }
        catch (JsonException)
        {
            throw new InvalidDataException($"Profile ExtensionIdsJson is corrupted: '{json}'.");
        }
    }

    private static void EnsureValidProfileIdAndEngine(Guid profileId, BrowserEngineType engineType)
    {
        if (profileId == Guid.Empty)
        {
            throw new ArgumentException("ProfileId cannot be empty.", nameof(profileId));
        }

        if (!Enum.IsDefined(engineType))
        {
            throw new ArgumentOutOfRangeException(nameof(engineType), engineType, "Unsupported browser engine type.");
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup of temp staging dir.
        }
    }

    private static void TryDeleteEmptyDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).FirstOrDefault() is null)
            {
                Directory.Delete(path, recursive: false);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }
}
