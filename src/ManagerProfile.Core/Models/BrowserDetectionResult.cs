using ManagerProfile.Core.Enums;

namespace ManagerProfile.Core.Models;

public sealed record BrowserDetectionResult(
    BrowserEngineType EngineType,
    string DisplayName,
    bool IsFound,
    string? ExecutablePath,
    string? Version,
    bool IsCustomPath,
    string Source,
    string? Message = null);
