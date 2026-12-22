namespace ManagerProfile.Core.Enums;

public enum CoreDownloadStage
{
    Downloading = 0,
    VerifyingChecksum = 1,
    Extracting = 2,
    Finalizing = 3,
    Completed = 4,
}
