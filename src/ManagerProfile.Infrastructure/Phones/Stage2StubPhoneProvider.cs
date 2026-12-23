using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Infrastructure.Phones;

/// <summary>
/// Placeholder adapter for Stage 2 real-device providers (ADB Box, iOS Box, Cloud API, Custom HTTP).
/// Returns clear Vietnamese status messages without crashing.
/// </summary>
public sealed class Stage2StubPhoneProvider : IPhoneProvider
{
    public Stage2StubPhoneProvider(PhoneProviderType providerType, PhoneOsSupport supportedOs)
    {
        if (providerType == PhoneProviderType.Simulated)
        {
            throw new ArgumentException("Simulated provider must use SimulatedPhoneProvider.", nameof(providerType));
        }

        ProviderType = providerType;
        SupportedOs = supportedOs;
        Capabilities = PhoneProviderCapabilities.ForProviderType(providerType);
    }

    public PhoneProviderType ProviderType { get; }
    public PhoneOsSupport SupportedOs { get; }
    public PhoneProviderCapabilities Capabilities { get; }

    public static IReadOnlyList<IPhoneProvider> CreateAll() =>
    [
        new Stage2StubPhoneProvider(PhoneProviderType.LocalAdbBox, PhoneOsSupport.Android),
        new Stage2StubPhoneProvider(PhoneProviderType.LocalIosBox, PhoneOsSupport.iOS),
        new Stage2StubPhoneProvider(PhoneProviderType.CloudApi, PhoneOsSupport.Both),
        new Stage2StubPhoneProvider(PhoneProviderType.CustomHttp, PhoneOsSupport.Both),
    ];

    public Task<PhoneProviderTestResult> TestConnectionAsync(
        PhoneProviderConfig config,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new PhoneProviderTestResult(
            Success: false,
            Message: BuiltInPhoneProviders.Stage2NotEnabledMessage));

    public Task<PhoneRuntimeSession> StartAsync(
        PhoneProfile phone,
        PhoneStartRequest? request = null,
        CancellationToken cancellationToken = default) =>
        Task.FromException<PhoneRuntimeSession>(new NotSupportedException(BuiltInPhoneProviders.Stage2NotEnabledMessage));

    public Task<bool> StopAsync(Guid phoneId, CancellationToken cancellationToken = default) =>
        Task.FromResult(false);

    public Task<PhoneRuntimeSession> RebootAsync(Guid phoneId, CancellationToken cancellationToken = default) =>
        Task.FromException<PhoneRuntimeSession>(new NotSupportedException(BuiltInPhoneProviders.Stage2NotEnabledMessage));

    public Task<PhoneTelemetry> GetTelemetryAsync(Guid phoneId, CancellationToken cancellationToken = default) =>
        Task.FromException<PhoneTelemetry>(new NotSupportedException(BuiltInPhoneProviders.Stage2NotEnabledMessage));

    public Task<IReadOnlyList<InstalledPhoneApp>> ListAppsAsync(Guid phoneId, CancellationToken cancellationToken = default) =>
        Task.FromException<IReadOnlyList<InstalledPhoneApp>>(new NotSupportedException(BuiltInPhoneProviders.Stage2NotEnabledMessage));

    public Task<InstalledPhoneApp> InstallAppAsync(
        Guid phoneId,
        PhoneInstallAppRequest request,
        CancellationToken cancellationToken = default) =>
        Task.FromException<InstalledPhoneApp>(new NotSupportedException(BuiltInPhoneProviders.Stage2NotEnabledMessage));

    public Task<bool> UninstallAppAsync(Guid phoneId, string packageId, CancellationToken cancellationToken = default) =>
        Task.FromException<bool>(new NotSupportedException(BuiltInPhoneProviders.Stage2NotEnabledMessage));

    public Task SendInputAsync(
        Guid phoneId,
        PhoneInputCommand command,
        CancellationToken cancellationToken = default) =>
        Task.FromException(new NotSupportedException(BuiltInPhoneProviders.Stage2NotEnabledMessage));

    public Task<PhoneScreenCaptureResult> CaptureScreenAsync(Guid phoneId, CancellationToken cancellationToken = default) =>
        Task.FromException<PhoneScreenCaptureResult>(new NotSupportedException(BuiltInPhoneProviders.Stage2NotEnabledMessage));

    public Task<IReadOnlyList<PhoneEventLogEntry>> GetEventLogAsync(Guid phoneId, CancellationToken cancellationToken = default) =>
        Task.FromException<IReadOnlyList<PhoneEventLogEntry>>(new NotSupportedException(BuiltInPhoneProviders.Stage2NotEnabledMessage));
}
