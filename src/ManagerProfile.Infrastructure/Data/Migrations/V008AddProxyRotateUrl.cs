using Microsoft.Data.Sqlite;

namespace ManagerProfile.Infrastructure.Data.Migrations;

public sealed class V008AddProxyRotateUrl : IDatabaseMigration
{
    public int Version => 8;
    public string Name => "AddProxyRotateUrl";

    public async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken)
    {
        await using (var alterCmd = connection.CreateCommand())
        {
            alterCmd.Transaction = transaction;
            alterCmd.CommandText = """
                ALTER TABLE Proxies ADD COLUMN RotateIpUrl TEXT NULL;
                ALTER TABLE Proxies ADD COLUMN LastRotatedAtUtc TEXT NULL;
                """;
            await alterCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using var versionCmd = connection.CreateCommand();
        versionCmd.Transaction = transaction;
        versionCmd.CommandText = "UPDATE AppSettings SET Value = '8', UpdatedAt = $now WHERE Key = 'app.schema_version';";
        versionCmd.Parameters.AddWithValue("$now", SqliteValueHelper.ToIsoUtc(DateTimeOffset.UtcNow));
        await versionCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
