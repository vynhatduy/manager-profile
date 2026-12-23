using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Models;
using Microsoft.Data.Sqlite;

namespace ManagerProfile.Infrastructure.Data.Migrations;

public sealed class V006AddRedroidProvider : IDatabaseMigration
{
    public int Version => 6;
    public string Name => "AddRedroidProvider";

    public async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken)
    {
        var nowUtc = DateTimeOffset.UtcNow;
        var nowIso = SqliteValueHelper.ToIsoUtc(nowUtc);
        var defaultSettingsJson = new RedroidProviderSettings().ToJson();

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
            seedCmd.Parameters.AddWithValue("$id", SqliteValueHelper.ToGuidString(BuiltInPhoneProviders.RedroidDockerId));
            seedCmd.Parameters.AddWithValue("$name", "Android Docker (Redroid)");
            seedCmd.Parameters.AddWithValue("$providerType", PhoneProviderType.RedroidDocker.ToString());
            seedCmd.Parameters.AddWithValue("$supportedOs", PhoneOsSupport.Android.ToString());
            seedCmd.Parameters.AddWithValue("$baseUrl", "docker://local");
            seedCmd.Parameters.AddWithValue("$credentialsJson", defaultSettingsJson);
            seedCmd.Parameters.AddWithValue("$isBuiltIn", 1);
            seedCmd.Parameters.AddWithValue("$isEnabled", 1);
            seedCmd.Parameters.AddWithValue("$createdAtUtc", nowIso);
            seedCmd.Parameters.AddWithValue("$updatedAtUtc", nowIso);
            await seedCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using var versionCmd = connection.CreateCommand();
        versionCmd.Transaction = transaction;
        versionCmd.CommandText = "UPDATE AppSettings SET Value = '6', UpdatedAt = $now WHERE Key = 'app.schema_version';";
        versionCmd.Parameters.AddWithValue("$now", nowIso);
        await versionCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
