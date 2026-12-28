using Microsoft.Data.Sqlite;

namespace ManagerProfile.Infrastructure.Data.Migrations;

public sealed class V011AddVpnProviders : IDatabaseMigration
{
    public int Version => 11;
    public string Name => "AddVpnProviders";

    public async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken)
    {
        var now = SqliteValueHelper.ToIsoUtc(DateTimeOffset.UtcNow);

        await using (var createCmd = connection.CreateCommand())
        {
            createCmd.Transaction = transaction;
            createCmd.CommandText = """
                CREATE TABLE IF NOT EXISTS VpnProviders (
                    Id TEXT PRIMARY KEY NOT NULL,
                    Name TEXT NOT NULL,
                    ProviderType TEXT NOT NULL,
                    SubscriptionUrl TEXT NULL,
                    ApiKeyOrToken TEXT NULL,
                    AutoSyncEnabled INTEGER NOT NULL DEFAULT 0 CHECK (AutoSyncEnabled IN (0, 1)),
                    LastSyncedAtUtc TEXT NULL,
                    LastSyncStatus TEXT NULL,
                    SyncedCount INTEGER NOT NULL DEFAULT 0 CHECK (SyncedCount >= 0),
                    CreatedAtUtc TEXT NOT NULL,
                    UpdatedAtUtc TEXT NOT NULL
                );

                CREATE INDEX IF NOT EXISTS IX_VpnProviders_ProviderType ON VpnProviders(ProviderType);
                """;
            await createCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using (var alterCmd = connection.CreateCommand())
        {
            alterCmd.Transaction = transaction;
            alterCmd.CommandText = """
                ALTER TABLE VpnProfiles ADD COLUMN ProviderId TEXT NULL;
                ALTER TABLE VpnProfiles ADD COLUMN ExternalId TEXT NULL;
                CREATE INDEX IF NOT EXISTS IX_VpnProfiles_ProviderId ON VpnProfiles(ProviderId);
                CREATE UNIQUE INDEX IF NOT EXISTS UX_VpnProfiles_Provider_ExternalId
                    ON VpnProfiles(ProviderId, ExternalId)
                    WHERE ProviderId IS NOT NULL AND ExternalId IS NOT NULL;
                """;
            await alterCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using (var versionCmd = connection.CreateCommand())
        {
            versionCmd.Transaction = transaction;
            versionCmd.CommandText = """
                UPDATE AppSettings SET Value = '11', UpdatedAt = $now WHERE Key = 'app.schema_version';
                """;
            versionCmd.Parameters.AddWithValue("$now", now);
            await versionCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
