using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Browsers;

public static class CorePathSafety
{
    public static string SanitizeSegment(string value, string paramName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"{paramName} cannot be null, empty, or whitespace.", paramName);
        }

        var trimmed = value.Trim();
        if (trimmed is "." or ".." ||
            trimmed.Contains("..", StringComparison.Ordinal) ||
            trimmed.Contains('/') ||
            trimmed.Contains('\\') ||
            trimmed.Contains('\0'))
        {
            throw new ArgumentException($"{paramName} contains invalid path traversal characters: '{value}'.", paramName);
        }

        foreach (var ch in trimmed)
        {
            if (!(char.IsAsciiLetterOrDigit(ch) || ch is '.' or '-' or '_'))
            {
                throw new ArgumentException($"{paramName} contains unsupported character '{ch}'. Allowed: ASCII letters, digits, '.', '-', '_'.", paramName);
            }
        }

        return trimmed;
    }

    public static string NormalizeSha256(string sha256)
    {
        if (string.IsNullOrWhiteSpace(sha256))
        {
            throw new ArgumentException("SHA-256 checksum cannot be empty.", nameof(sha256));
        }

        var normalized = sha256.Trim();
        if (normalized.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized["sha256:".Length..].Trim();
        }

        if (normalized.Length != 64 || !IsHexString(normalized))
        {
            throw new ArgumentException($"Invalid SHA-256 checksum format: expected 64 hexadecimal characters.", nameof(sha256));
        }

        return normalized.ToLowerInvariant();
    }

    public static bool IsPathInsideDirectory(string candidatePath, string rootDirectory)
    {
        if (string.IsNullOrWhiteSpace(candidatePath) || string.IsNullOrWhiteSpace(rootDirectory))
        {
            return false;
        }

        var fullRoot = Path.GetFullPath(rootDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var fullCandidate = Path.GetFullPath(candidatePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var rootWithSeparator = fullRoot + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        return fullCandidate.StartsWith(rootWithSeparator, comparison);
    }

    public static void ValidatePackage(CorePackageDescriptor package)
    {
        ArgumentNullException.ThrowIfNull(package);

        if (string.IsNullOrWhiteSpace(package.Name))
        {
            throw new ArgumentException("Package Name cannot be empty.", nameof(package));
        }

        _ = SanitizeSegment(package.Version, nameof(package.Version));

        if (!Enum.IsDefined(package.EngineType))
        {
            throw new ArgumentOutOfRangeException(nameof(package.EngineType), package.EngineType, "Unsupported browser engine type.");
        }

        if (!Uri.TryCreate(package.DownloadUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException($"Package DownloadUrl must be an absolute HTTP or HTTPS URL: '{package.DownloadUrl}'.", nameof(package));
        }

        if (package.ExpectedSha256 is not null)
        {
            _ = NormalizeSha256(package.ExpectedSha256);
        }

        if (!string.IsNullOrWhiteSpace(package.RelativeExecutablePath))
        {
            ValidateRelativePath(package.RelativeExecutablePath, nameof(package.RelativeExecutablePath));
        }
    }

    public static void ValidateRelativePath(string relativePath, string paramName)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            throw new ArgumentException($"{paramName} cannot be empty.", paramName);
        }

        if (relativePath.Contains('\0') || Path.IsPathRooted(relativePath) ||
            relativePath.StartsWith('/') || relativePath.StartsWith('\\') ||
            HasWindowsDrivePrefix(relativePath))
        {
            throw new ArgumentException($"{paramName} must be a safe relative path: '{relativePath}'.", paramName);
        }

        var segments = relativePath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(s => s is ".." or "."))
        {
            throw new ArgumentException($"{paramName} cannot contain path traversal segments: '{relativePath}'.", paramName);
        }
    }

    private static bool IsHexString(string value)
    {
        foreach (var ch in value)
        {
            if (!Uri.IsHexDigit(ch))
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasWindowsDrivePrefix(string value) =>
        value.Length >= 2 && char.IsAsciiLetter(value[0]) && value[1] == ':';
}
