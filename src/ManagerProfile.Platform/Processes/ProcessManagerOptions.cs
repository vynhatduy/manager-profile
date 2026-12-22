namespace ManagerProfile.Platform.Processes;

public sealed class ProcessManagerOptions
{
    public TimeSpan DefaultGracefulTimeout { get; init; } = TimeSpan.FromSeconds(1.5);
    public TimeSpan ForceKillWaitTimeout { get; init; } = TimeSpan.FromSeconds(1.0);
    public TimeSpan UnexpectedExitGroupGraceTimeout { get; init; } = TimeSpan.FromMilliseconds(250);
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMilliseconds(25);
    public bool KillRemainingGroupOnUnexpectedExit { get; init; } = true;
    public string? SetsidPathOverride { get; init; }
}
