namespace ManagerProfile.Infrastructure.Launching;

public sealed class ChromiumLauncherOptions
{
    public TimeSpan CdpReadyTimeout { get; init; } = TimeSpan.FromSeconds(15);
    public TimeSpan CdpCommandTimeout { get; init; } = TimeSpan.FromSeconds(5);
}
