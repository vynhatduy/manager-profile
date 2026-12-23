using ManagerProfile.Core.Enums;

namespace ManagerProfile.Core.Browsers;

public static class CoreArchiveFormatDetector
{
    public static CoreArchiveFormat Detect(string urlOrFileName)
    {
        if (string.IsNullOrWhiteSpace(urlOrFileName))
        {
            throw new ArgumentException("Archive URL or filename cannot be empty.", nameof(urlOrFileName));
        }

        var pathPart = urlOrFileName.Trim();
        if (Uri.TryCreate(pathPart, UriKind.Absolute, out var uri))
        {
            pathPart = uri.AbsolutePath;
        }
        else
        {
            var queryIndex = pathPart.IndexOfAny(['?', '#']);
            if (queryIndex >= 0)
            {
                pathPart = pathPart[..queryIndex];
            }
        }

        if (pathPart.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) ||
            pathPart.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase))
        {
            return CoreArchiveFormat.TarGz;
        }

        if (pathPart.EndsWith(".tar.xz", StringComparison.OrdinalIgnoreCase) ||
            pathPart.EndsWith(".txz", StringComparison.OrdinalIgnoreCase))
        {
            return CoreArchiveFormat.TarXz;
        }

        if (pathPart.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            return CoreArchiveFormat.Zip;
        }

        if (pathPart.EndsWith(".deb", StringComparison.OrdinalIgnoreCase))
        {
            return CoreArchiveFormat.Deb;
        }

        throw new NotSupportedException($"Unsupported core archive format for '{urlOrFileName}'. Supported formats: .zip, .tar.gz, .tgz, .tar.xz, .txz, .deb.");
    }

    public static string GetFileExtension(CoreArchiveFormat format) => format switch
    {
        CoreArchiveFormat.Zip => ".zip",
        CoreArchiveFormat.TarGz => ".tar.gz",
        CoreArchiveFormat.TarXz => ".tar.xz",
        CoreArchiveFormat.Deb => ".deb",
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unsupported archive format."),
    };
}
