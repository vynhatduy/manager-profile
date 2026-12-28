using Microsoft.Data.Sqlite;

namespace ManagerProfile.Infrastructure.Data.Migrations;

public sealed class V009AddProfileSoftDelete : IDatabaseMigration
{
    public int Version => 9;
    public string Name => "AddProfileSoftDelete";

    public async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken)
    {
        var now = SqliteValueHelper.ToIsoUtc(DateTimeOffset.UtcNow);

        await using (var alterCmd = connection.CreateCommand())
        {
            alterCmd.Transaction = transaction;
            alterCmd.CommandText = """
                ALTER TABLE Profiles ADD COLUMN DeletedAtUtc TEXT NULL;
                CREATE INDEX IF NOT EXISTS IX_Profiles_DeletedAtUtc ON Profiles(DeletedAtUtc);
                """;
            await alterCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using (var versionCmd = connection.CreateCommand())
        {
            versionCmd.Transaction = transaction;
            versionCmd.CommandText = """
                UPDATE AppSettings SET Value = '9', UpdatedAt = $now WHERE Key = 'app.schema_version';
                INSERT OR IGNORE INTO AppSettings (Key, Value, UpdatedAt) VALUES ('trash.retention_days', '30', $now);
                """;
            versionCmd.Parameters.AddWithValue("$now", now);
            await versionCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
