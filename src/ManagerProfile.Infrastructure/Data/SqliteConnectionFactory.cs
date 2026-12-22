using Microsoft.Data.Sqlite;

namespace ManagerProfile.Infrastructure.Data;

public sealed class SqliteConnectionFactory
{
    public SqliteOptions Options { get; }

    public SqliteConnectionFactory(SqliteOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        Options = options;
    }

    public async Task<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken = default)
    {
        EnsureDirectoryExists();

        var connection = new SqliteConnection(Options.ConnectionString);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;";
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public void ClearPools() => SqliteConnection.ClearAllPools();

    private void EnsureDirectoryExists()
    {
        if (Options.IsInMemory)
        {
            return;
        }

        var fullPath = Path.GetFullPath(Options.DatabasePath);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
    }
}
