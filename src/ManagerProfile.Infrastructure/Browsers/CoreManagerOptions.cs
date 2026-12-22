namespace ManagerProfile.Infrastructure.Browsers;

public sealed class CoreManagerOptions
{
    public string CoresDirectory { get; }
    public int DownloadBufferSize { get; init; } = 81920;

    public CoreManagerOptions(string? coresDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(coresDirectory))
        {
            var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(baseDir))
            {
                baseDir = AppContext.BaseDirectory;
            }

            CoresDirectory = Path.GetFullPath(Path.Combine(baseDir, "ManagerProfile", "cores"));
        }
        else
        {
            CoresDirectory = Path.GetFullPath(coresDirectory);
        }
    }
}
