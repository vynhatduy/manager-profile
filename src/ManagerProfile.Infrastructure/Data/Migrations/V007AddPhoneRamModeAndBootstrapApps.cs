using Microsoft.Data.Sqlite;

namespace ManagerProfile.Infrastructure.Data.Migrations;

public sealed class V007AddPhoneRamModeAndBootstrapApps : IDatabaseMigration
{
    public int Version => 7;
    public string Name => "AddPhoneRamModeAndBootstrapApps";

    public async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken)
    {
        await using (var alterCmd = connection.CreateCommand())
        {
            alterCmd.Transaction = transaction;
            alterCmd.CommandText = """
                ALTER TABLE PhoneProfiles ADD COLUMN RamMode INTEGER NOT NULL DEFAULT 1;
                ALTER TABLE PhoneProfiles ADD COLUMN BootstrapAppsJson TEXT NOT NULL DEFAULT '[]';
                ALTER TABLE PhoneProfiles ADD COLUMN InstalledBootstrapAppsJson TEXT NOT NULL DEFAULT '[]';
                """;
            await alterCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using var versionCmd = connection.CreateCommand();
        versionCmd.Transaction = transaction;
        versionCmd.CommandText = "UPDATE AppSettings SET Value = '7', UpdatedAt = $now WHERE Key = 'app.schema_version';";
        versionCmd.Parameters.AddWithValue("$now", SqliteValueHelper.ToIsoUtc(DateTimeOffset.UtcNow));
        await versionCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
