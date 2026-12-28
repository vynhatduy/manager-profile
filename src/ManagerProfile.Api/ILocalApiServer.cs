namespace ManagerProfile.Api;

public interface ILocalApiServer : IAsyncDisposable
{
    bool IsRunning { get; }
    string? ListeningUrl { get; }
    int? ListeningPort { get; }
    Task<string> StartAsync(CancellationToken cancellationToken = default);
    Task StopAsync(CancellationToken cancellationToken = default);
    void UpdateAuthConfiguration(bool requireAuth, string? apiKey) { }
}
