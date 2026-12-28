using Microsoft.Data.Sqlite;

namespace ManagerProfile.Infrastructure.Data.Migrations;

public sealed class V010AddVpnProfilesAndNetworkMode : IDatabaseMigration
{
    public int Version => 10;
    public string Name => "AddVpnProfilesAndNetworkMode";

    public async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken)
    {
        var now = SqliteValueHelper.ToIsoUtc(DateTimeOffset.UtcNow);

        await using (var createCmd = connection.CreateCommand())
        {
            createCmd.Transaction = transaction;
            createCmd.CommandText = """
                CREATE TABLE IF NOT EXISTS VpnProfiles (
                    Id TEXT PRIMARY KEY NOT NULL,
                    Name TEXT NOT NULL,
                    Protocol TEXT NOT NULL,
                    RawConfigOrUri TEXT NOT NULL,
                    ServerAddress TEXT NOT NULL,
                    ServerPort INTEGER NOT NULL CHECK (ServerPort BETWEEN 1 AND 65535),
                    CountryCode TEXT NULL,
                    Timezone TEXT NULL,
                    Locale TEXT NULL,
                    LastCheckedIp TEXT NULL,
                    LatencyMs INTEGER NULL CHECK (LatencyMs IS NULL OR LatencyMs >= 0),
                    Status TEXT NOT NULL DEFAULT 'Unknown',
                    Notes TEXT NULL,
                    CreatedAtUtc TEXT NOT NULL,
                    UpdatedAtUtc TEXT NOT NULL
                );

                CREATE INDEX IF NOT EXISTS IX_VpnProfiles_Status ON VpnProfiles(Status);
                CREATE INDEX IF NOT EXISTS IX_VpnProfiles_Protocol ON VpnProfiles(Protocol);
                """;
            await createCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using (var alterCmd = connection.CreateCommand())
        {
            alterCmd.Transaction = transaction;
            alterCmd.CommandText = """
                ALTER TABLE Profiles ADD COLUMN NetworkMode INTEGER NOT NULL DEFAULT 0;
                ALTER TABLE Profiles ADD COLUMN VpnProfileId TEXT NULL;
                CREATE INDEX IF NOT EXISTS IX_Profiles_NetworkMode ON Profiles(NetworkMode);
                CREATE INDEX IF NOT EXISTS IX_Profiles_VpnProfileId ON Profiles(VpnProfileId);
                UPDATE Profiles SET NetworkMode = 1 WHERE ProxyId IS NOT NULL;
                """;
            await alterCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using (var versionCmd = connection.CreateCommand())
        {
            versionCmd.Transaction = transaction;
            versionCmd.CommandText = """
                UPDATE AppSettings SET Value = '10', UpdatedAt = $now WHERE Key = 'app.schema_version';
                """;
            versionCmd.Parameters.AddWithValue("$now", now);
            await versionCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
