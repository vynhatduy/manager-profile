namespace ManagerProfile.Core.Interfaces;

public interface IDatabaseInitializer
{
    Task InitializeAsync(CancellationToken cancellationToken = default);
    Task<int> GetCurrentSchemaVersionAsync(CancellationToken cancellationToken = default);
}
