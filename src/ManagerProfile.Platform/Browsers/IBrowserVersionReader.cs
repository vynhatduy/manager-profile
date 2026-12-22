namespace ManagerProfile.Platform.Browsers;

public interface IBrowserVersionReader
{
    Task<string?> ReadVersionAsync(string executablePath, CancellationToken cancellationToken = default);
}
