using ManagerProfile.Core.Enums;

namespace ManagerProfile.Core.Models;

public sealed record CoreDownloadProgress(
    CoreDownloadStage Stage,
    long BytesReceived,
    long? TotalBytes,
    double? Percentage,
    string Message);
