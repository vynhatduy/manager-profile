using ManagerProfile.Core.Entities;
using Microsoft.Data.Sqlite;

namespace ManagerProfile.Infrastructure.Data.Migrations;

public sealed class V005AddCloudPhones : IDatabaseMigration
{
    public int Version => 5;
    public string Name => "AddCloudPhones";

    public async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken)
    {
        await using (var schemaCmd = connection.CreateCommand())
        {
            schemaCmd.Transaction = transaction;
            schemaCmd.CommandText = """
                CREATE TABLE IF NOT EXISTS PhoneProviders (
                    Id TEXT PRIMARY KEY NOT NULL,
                    Name TEXT NOT NULL,
                    ProviderType TEXT NOT NULL,
                    SupportedOs TEXT NOT NULL,
                    BaseUrl TEXT NULL,
                    CredentialsJson TEXT NOT NULL DEFAULT '{}',
                    IsBuiltIn INTEGER NOT NULL DEFAULT 0 CHECK (IsBuiltIn IN (0, 1)),
                    IsEnabled INTEGER NOT NULL DEFAULT 1 CHECK (IsEnabled IN (0, 1)),
                    CreatedAtUtc TEXT NOT NULL,
                    UpdatedAtUtc TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS PhoneProfiles (
                    Id TEXT PRIMARY KEY NOT NULL,
                    Name TEXT NOT NULL,
                    OsType TEXT NOT NULL,
                    ProviderId TEXT NOT NULL,
                    RemoteDeviceId TEXT NULL,
                    GroupId TEXT NULL,
                    ProxyId TEXT NULL,
                    Notes TEXT NULL,
                    DataDirectory TEXT NOT NULL,
                    DeviceSpecJson TEXT NOT NULL DEFAULT '{}',
                    Status TEXT NOT NULL DEFAULT 'Stopped',
                    CreatedAtUtc TEXT NOT NULL,
                    UpdatedAtUtc TEXT NOT NULL,
                    LastStartedAtUtc TEXT NULL,
                    FOREIGN KEY (ProviderId) REFERENCES PhoneProviders(Id) ON DELETE RESTRICT,
                    FOREIGN KEY (GroupId) REFERENCES Groups(Id) ON DELETE SET NULL,
                    FOREIGN KEY (ProxyId) REFERENCES Proxies(Id) ON DELETE SET NULL
                );

                CREATE TABLE IF NOT EXISTS PhoneProfileTags (
                    PhoneProfileId TEXT NOT NULL,
                    TagId TEXT NOT NULL,
                    PRIMARY KEY (PhoneProfileId, TagId),
                    FOREIGN KEY (PhoneProfileId) REFERENCES PhoneProfiles(Id) ON DELETE CASCADE,
                    FOREIGN KEY (TagId) REFERENCES Tags(Id) ON DELETE CASCADE
                );

                CREATE INDEX IF NOT EXISTS IX_PhoneProfiles_OsType ON PhoneProfiles(OsType);
                CREATE INDEX IF NOT EXISTS IX_PhoneProfiles_ProviderId ON PhoneProfiles(ProviderId);
                CREATE INDEX IF NOT EXISTS IX_PhoneProfiles_GroupId ON PhoneProfiles(GroupId);
                CREATE INDEX IF NOT EXISTS IX_PhoneProfiles_ProxyId ON PhoneProfiles(ProxyId);
                CREATE INDEX IF NOT EXISTS IX_PhoneProfiles_Status ON PhoneProfiles(Status);
                CREATE INDEX IF NOT EXISTS IX_PhoneProfileTags_TagId ON PhoneProfileTags(TagId);
                """;
            await schemaCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        var nowUtc = DateTimeOffset.UtcNow;
        var nowIso = SqliteValueHelper.ToIsoUtc(nowUtc);

        await using (var seedCmd = connection.CreateCommand())
        {
            seedCmd.Transaction = transaction;
            seedCmd.CommandText = """
                INSERT OR IGNORE INTO PhoneProviders (
                    Id, Name, ProviderType, SupportedOs, BaseUrl, CredentialsJson,
                    IsBuiltIn, IsEnabled, CreatedAtUtc, UpdatedAtUtc
                ) VALUES (
                    $id, $name, $providerType, $supportedOs, $baseUrl, $credentialsJson,
                    $isBuiltIn, $isEnabled, $createdAtUtc, $updatedAtUtc
                );
                """;
            var idParam = seedCmd.Parameters.Add("$id", SqliteType.Text);
            var nameParam = seedCmd.Parameters.Add("$name", SqliteType.Text);
            var typeParam = seedCmd.Parameters.Add("$providerType", SqliteType.Text);
            var osParam = seedCmd.Parameters.Add("$supportedOs", SqliteType.Text);
            var urlParam = seedCmd.Parameters.Add("$baseUrl", SqliteType.Text);
            var credParam = seedCmd.Parameters.Add("$credentialsJson", SqliteType.Text);
            var builtInParam = seedCmd.Parameters.Add("$isBuiltIn", SqliteType.Integer);
            var enabledParam = seedCmd.Parameters.Add("$isEnabled", SqliteType.Integer);
            var createdParam = seedCmd.Parameters.Add("$createdAtUtc", SqliteType.Text);
            var updatedParam = seedCmd.Parameters.Add("$updatedAtUtc", SqliteType.Text);

            foreach (var provider in BuiltInPhoneProviders.CreateDefaults(nowUtc))
            {
                idParam.Value = SqliteValueHelper.ToGuidString(provider.Id);
                nameParam.Value = provider.Name;
                typeParam.Value = provider.ProviderType.ToString();
                osParam.Value = provider.SupportedOs.ToString();
                urlParam.Value = SqliteValueHelper.ToNullableParam(provider.BaseUrl);
                credParam.Value = provider.CredentialsJson;
                builtInParam.Value = provider.IsBuiltIn ? 1 : 0;
                enabledParam.Value = provider.IsEnabled ? 1 : 0;
                createdParam.Value = nowIso;
                updatedParam.Value = nowIso;
                await seedCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        await using var versionCmd = connection.CreateCommand();
        versionCmd.Transaction = transaction;
        versionCmd.CommandText = "UPDATE AppSettings SET Value = '5', UpdatedAt = $now WHERE Key = 'app.schema_version';";
        versionCmd.Parameters.AddWithValue("$now", nowIso);
        await versionCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
