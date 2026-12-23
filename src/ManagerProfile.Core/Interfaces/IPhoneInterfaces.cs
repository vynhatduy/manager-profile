using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Interfaces;

public interface IMobileDeviceSpecGenerator
{
    MobileDeviceSpec Generate(
        PhoneOsType osType,
        int? seed = null,
        string? preferredBrand = null,
        string? timezone = null,
        string? locale = null);

    IReadOnlyList<string> ValidateConsistency(MobileDeviceSpec spec);
}

public interface IPhoneProvider
{
    PhoneProviderType ProviderType { get; }
    PhoneOsSupport SupportedOs { get; }
    PhoneProviderCapabilities Capabilities { get; }

    Task<PhoneProviderTestResult> TestConnectionAsync(
        PhoneProviderConfig config,
        CancellationToken cancellationToken = default);

    Task<PhoneRuntimeSession> StartAsync(
        PhoneProfile phone,
        PhoneStartRequest? request = null,
        CancellationToken cancellationToken = default);

    Task<bool> StopAsync(
        Guid phoneId,
        CancellationToken cancellationToken = default);

    Task<PhoneRuntimeSession> RebootAsync(
        Guid phoneId,
        CancellationToken cancellationToken = default);

    Task<PhoneTelemetry> GetTelemetryAsync(
        Guid phoneId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<InstalledPhoneApp>> ListAppsAsync(
        Guid phoneId,
        CancellationToken cancellationToken = default);

    Task<InstalledPhoneApp> InstallAppAsync(
        Guid phoneId,
        PhoneInstallAppRequest request,
        CancellationToken cancellationToken = default);

    Task<bool> UninstallAppAsync(
        Guid phoneId,
        string packageId,
        CancellationToken cancellationToken = default);

    Task SendInputAsync(
        Guid phoneId,
        PhoneInputCommand command,
        CancellationToken cancellationToken = default);

    Task<PhoneScreenCaptureResult> CaptureScreenAsync(
        Guid phoneId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PhoneEventLogEntry>> GetEventLogAsync(
        Guid phoneId,
        CancellationToken cancellationToken = default);
}

public interface IPhoneProviderRepository
{
    Task<PhoneProviderConfig> CreateAsync(PhoneProviderConfig provider, CancellationToken cancellationToken = default);
    Task<PhoneProviderConfig?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<PhoneProviderConfig?> GetByTypeAsync(PhoneProviderType providerType, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PhoneProviderConfig>> GetAllAsync(CancellationToken cancellationToken = default);
    Task<bool> UpdateAsync(PhoneProviderConfig provider, CancellationToken cancellationToken = default);
    Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default);
}

public interface IPhoneProfileRepository
{
    Task<PhoneProfile> CreateAsync(PhoneProfile phone, CancellationToken cancellationToken = default);
    Task<PhoneProfile?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PhoneProfile>> GetAllAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PhoneProfile>> QueryAsync(PhoneQueryFilter filter, CancellationToken cancellationToken = default);
    Task<bool> UpdateAsync(PhoneProfile phone, CancellationToken cancellationToken = default);
    Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Guid>> GetTagIdsAsync(Guid phoneId, CancellationToken cancellationToken = default);
    Task SetTagsAsync(Guid phoneId, IEnumerable<Guid> tagIds, CancellationToken cancellationToken = default);
    Task AddTagAsync(Guid phoneId, Guid tagId, CancellationToken cancellationToken = default);
    Task<bool> RemoveTagAsync(Guid phoneId, Guid tagId, CancellationToken cancellationToken = default);
}

public interface IPhoneManagerService
{
    event EventHandler<PhoneBootstrapProgressEventArgs>? BootstrapProgressChanged;

    Task<IReadOnlyList<(PhoneProviderConfig Config, PhoneProviderCapabilities Capabilities)>> GetProvidersAsync(
        CancellationToken cancellationToken = default);

    Task<PhoneProviderTestResult> TestProviderConnectionAsync(
        Guid providerId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PhoneProfile>> ListAsync(
        PhoneQueryFilter? filter = null,
        CancellationToken cancellationToken = default);

    Task<PhoneProfile?> GetByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    Task<PhoneProfile> CreateAsync(
        CreatePhoneProfileRequest request,
        CancellationToken cancellationToken = default);

    Task<PhoneProfile> UpdateAsync(
        Guid id,
        UpdatePhoneProfileRequest request,
        CancellationToken cancellationToken = default);

    Task<PhoneProfile> CloneAsync(
        Guid id,
        string? newName = null,
        CancellationToken cancellationToken = default);

    Task<bool> DeleteAsync(
        Guid id,
        bool force = false,
        CancellationToken cancellationToken = default);

    Task<PhoneRuntimeSession> StartAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    PhoneBootstrapInstallSummary? GetLastBootstrapSummary(Guid id);

    Task<PhoneBootstrapInstallSummary> RetryBootstrapAppsAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    Task<bool> StopAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    Task<PhoneRuntimeSession> RebootAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    PhoneRuntimeSession? GetSession(Guid id);

    Task<PhoneTelemetry?> GetTelemetryAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<InstalledPhoneApp>> ListAppsAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    Task<InstalledPhoneApp> InstallAppAsync(
        Guid id,
        PhoneInstallAppRequest request,
        CancellationToken cancellationToken = default);

    Task<bool> UninstallAppAsync(
        Guid id,
        string packageId,
        CancellationToken cancellationToken = default);

    Task SendInputAsync(
        Guid id,
        PhoneInputCommand command,
        CancellationToken cancellationToken = default);

    Task<PhoneScreenCaptureResult> CaptureScreenAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PhoneEventLogEntry>> GetEventLogAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    Task StopAllAsync(CancellationToken cancellationToken = default);
}
