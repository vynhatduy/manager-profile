namespace ManagerProfile.Core.Storage;

public static class ProfileArchiveExcludeRules
{
    public const string ManifestEntryName = ".managerprofile-manifest.json";

    public static readonly IReadOnlySet<string> ExcludedDirectoryNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Cache",
        "Code Cache",
        "GPUCache",
        "GrShaderCache",
        "DawnCache",
        "ShaderCache",
        "Crashpad",
    };

    public static readonly IReadOnlySet<string> ExcludedFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "SingletonLock",
        "SingletonSocket",
        "SingletonCookie",
    };

    private static readonly string[][] ExcludedDirectorySequences =
    [
        ["Service Worker", "CacheStorage"],
    ];

    public static bool IsExcludedDirectory(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return false;
        }

        var segments = SplitSegments(relativePath);
        if (segments.Length == 0)
        {
            return false;
        }

        for (var i = 0; i < segments.Length; i++)
        {
            if (ExcludedDirectoryNames.Contains(segments[i]))
            {
                return true;
            }
        }

        foreach (var sequence in ExcludedDirectorySequences)
        {
            if (ContainsSequence(segments, sequence, exclusiveEndIndex: segments.Length))
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsExcludedFile(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return false;
        }

        var segments = SplitSegments(relativePath);
        if (segments.Length == 0)
        {
            return false;
        }

        var fileName = segments[^1];
        if (ExcludedFileNames.Contains(fileName) ||
            string.Equals(fileName, ManifestEntryName, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Also exclude any file nested under an excluded directory segment or sequence.
        for (var i = 0; i < segments.Length - 1; i++)
        {
            if (ExcludedDirectoryNames.Contains(segments[i]))
            {
                return true;
            }
        }

        foreach (var sequence in ExcludedDirectorySequences)
        {
            if (ContainsSequence(segments, sequence, exclusiveEndIndex: segments.Length - 1))
            {
                return true;
            }
        }

        return false;
    }

    private static string[] SplitSegments(string relativePath) =>
        relativePath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);

    private static bool ContainsSequence(string[] segments, string[] sequence, int exclusiveEndIndex)
    {
        var maxStart = exclusiveEndIndex - sequence.Length;
        for (var start = 0; start <= maxStart; start++)
        {
            var matched = true;
            for (var i = 0; i < sequence.Length; i++)
            {
                if (!string.Equals(segments[start + i], sequence[i], StringComparison.OrdinalIgnoreCase))
                {
                    matched = false;
                    break;
                }
            }

            if (matched)
            {
                return true;
            }
        }

        return false;
    }
}
