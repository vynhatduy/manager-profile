namespace ManagerProfile.Infrastructure.Data;

public sealed class SqliteOptions
{
    public string DatabasePath { get; }

    public SqliteOptions(string? databasePath = null)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(baseDir))
            {
                baseDir = AppContext.BaseDirectory;
            }

            DatabasePath = Path.Combine(baseDir, "ManagerProfile", "manager_profile.db");
        }
        else
        {
            DatabasePath = databasePath;
        }
    }

    public bool IsInMemory =>
        string.Equals(DatabasePath, ":memory:", StringComparison.OrdinalIgnoreCase);

    public string ConnectionString =>
        IsInMemory
            ? "Data Source=:memory:;Cache=Shared"
            : $"Data Source={DatabasePath};Mode=ReadWriteCreate;Cache=Default";
}
