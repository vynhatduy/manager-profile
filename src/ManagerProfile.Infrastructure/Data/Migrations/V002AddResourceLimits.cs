using Microsoft.Data.Sqlite;

namespace ManagerProfile.Infrastructure.Data.Migrations;

public sealed class V002AddResourceLimits : IDatabaseMigration
{
    public int Version => 2;
    public string Name => "AddResourceLimits";

    public async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            ALTER TABLE Profiles ADD COLUMN ResourceLimitJson TEXT NOT NULL DEFAULT '{}';
            UPDATE AppSettings SET Value = '2', UpdatedAt = $now WHERE Key = 'app.schema_version';
            """;
        command.Parameters.AddWithValue("$now", SqliteValueHelper.ToIsoUtc(DateTimeOffset.UtcNow));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
