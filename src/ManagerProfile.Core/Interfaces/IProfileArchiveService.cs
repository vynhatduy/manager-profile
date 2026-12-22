using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Interfaces;

public interface IProfileArchiveService
{
    Task<ProfileArchiveResult> ArchiveProfileAsync(
        Guid profileId,
        BrowserEngineType engineType,
        string sourceUserDataDir,
        string outputArchivePath,
        string machineId,
        CoreArchiveFormat format = CoreArchiveFormat.TarGz,
        CancellationToken cancellationToken = default);

    Task<ProfileArchiveManifest?> ExtractArchiveAsync(
        string archivePath,
        CoreArchiveFormat format,
        string destinationUserDataDir,
        Guid? expectedProfileId = null,
        BrowserEngineType? expectedEngineType = null,
        string? expectedArchiveSha256 = null,
        CancellationToken cancellationToken = default);
}
