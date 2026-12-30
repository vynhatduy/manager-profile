using Microsoft.Data.Sqlite;

namespace ManagerProfile.Infrastructure.Data.Migrations;

public sealed class V012AddPhoneVpnNetworkMode : IDatabaseMigration
{
    public int Version => 12;
    public string Name => "AddPhoneVpnNetworkMode";

    public async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken)
    {
        var now = SqliteValueHelper.ToIsoUtc(DateTimeOffset.UtcNow);

        await using (var alterCmd = connection.CreateCommand())
        {
            alterCmd.Transaction = transaction;
            alterCmd.CommandText = """
                ALTER TABLE PhoneProfiles ADD COLUMN NetworkMode INTEGER NOT NULL DEFAULT 0;
                ALTER TABLE PhoneProfiles ADD COLUMN VpnProfileId TEXT NULL;
                ALTER TABLE PhoneProfiles ADD COLUMN UseSimulatedSim INTEGER NOT NULL DEFAULT 0 CHECK (UseSimulatedSim IN (0, 1));
                CREATE INDEX IF NOT EXISTS IX_PhoneProfiles_NetworkMode ON PhoneProfiles(NetworkMode);
                CREATE INDEX IF NOT EXISTS IX_PhoneProfiles_VpnProfileId ON PhoneProfiles(VpnProfileId);
                UPDATE PhoneProfiles SET NetworkMode = 1 WHERE ProxyId IS NOT NULL;
                """;
            await alterCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using (var versionCmd = connection.CreateCommand())
        {
            versionCmd.Transaction = transaction;
            versionCmd.CommandText = """
                UPDATE AppSettings SET Value = '12', UpdatedAt = $now WHERE Key = 'app.schema_version';
                """;
            versionCmd.Parameters.AddWithValue("$now", now);
            await versionCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
