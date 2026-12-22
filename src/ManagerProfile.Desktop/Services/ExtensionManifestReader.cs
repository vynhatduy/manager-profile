using System.Text.Json;

namespace ManagerProfile.Desktop.Services;

public sealed record ExtensionManifestInfo(
    string Name,
    string? Version,
    string? Description,
    bool HasManifest);

public static class ExtensionManifestReader
{
    public static ExtensionManifestInfo Read(string directoryPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);
        var fullDir = Path.GetFullPath(directoryPath.Trim());
        if (!Directory.Exists(fullDir))
        {
            throw new DirectoryNotFoundException($"Extension directory not found: '{fullDir}'.");
        }

        var fallbackName = new DirectoryInfo(fullDir).Name;
        if (string.IsNullOrWhiteSpace(fallbackName))
        {
            fallbackName = "Unpacked Extension";
        }

        var manifestPath = Path.Combine(fullDir, "manifest.json");
        if (!File.Exists(manifestPath))
        {
            return new ExtensionManifestInfo(fallbackName, null, null, HasManifest: false);
        }

        try
        {
            var json = File.ReadAllText(manifestPath);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new ExtensionManifestInfo(fallbackName, null, null, HasManifest: false);
            }

            var rawName = ReadString(root, "name");
            var name = !string.IsNullOrWhiteSpace(rawName) && !rawName.StartsWith("__MSG_", StringComparison.Ordinal)
                ? rawName.Trim()
                : fallbackName;
            var version = ReadString(root, "version")?.Trim();
            var description = ReadString(root, "description");
            if (description is not null && description.StartsWith("__MSG_", StringComparison.Ordinal))
            {
                description = null;
            }

            return new ExtensionManifestInfo(name, version, description?.Trim(), HasManifest: true);
        }
        catch
        {
            return new ExtensionManifestInfo(fallbackName, null, null, HasManifest: false);
        }
    }

    private static string? ReadString(JsonElement obj, string propertyName) =>
        obj.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;
}
