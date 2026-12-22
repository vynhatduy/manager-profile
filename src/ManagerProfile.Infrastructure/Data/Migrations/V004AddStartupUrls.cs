using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace ManagerProfile.Infrastructure.Data.Migrations;

public sealed class V004AddStartupUrls : IDatabaseMigration
{
    public int Version => 4;
    public string Name => "AddStartupUrls";

    public async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken)
    {
        await using (var alterCmd = connection.CreateCommand())
        {
            alterCmd.Transaction = transaction;
            alterCmd.CommandText = """
                ALTER TABLE Profiles ADD COLUMN StartupUrlsJson TEXT NOT NULL DEFAULT '[]';
                """;
            await alterCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        // Safely backfill StartupUrlsJson from legacy StartupUrl using parameterized JSON serialization.
        var legacyRows = new List<(string Id, string Url)>();
        await using (var selectCmd = connection.CreateCommand())
        {
            selectCmd.Transaction = transaction;
            selectCmd.CommandText = """
                SELECT Id, StartupUrl
                FROM Profiles
                WHERE StartupUrl IS NOT NULL AND TRIM(StartupUrl) <> '';
                """;
            await using var reader = await selectCmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                legacyRows.Add((reader.GetString(0), reader.GetString(1).Trim()));
            }
        }

        if (legacyRows.Count > 0)
        {
            await using var updateCmd = connection.CreateCommand();
            updateCmd.Transaction = transaction;
            updateCmd.CommandText = "UPDATE Profiles SET StartupUrlsJson = $json WHERE Id = $id;";
            var jsonParam = updateCmd.Parameters.Add("$json", SqliteType.Text);
            var idParam = updateCmd.Parameters.Add("$id", SqliteType.Text);

            foreach (var (id, url) in legacyRows)
            {
                jsonParam.Value = JsonSerializer.Serialize(new[] { url });
                idParam.Value = id;
                await updateCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        await using var versionCmd = connection.CreateCommand();
        versionCmd.Transaction = transaction;
        versionCmd.CommandText = "UPDATE AppSettings SET Value = '4', UpdatedAt = $now WHERE Key = 'app.schema_version';";
        versionCmd.Parameters.AddWithValue("$now", SqliteValueHelper.ToIsoUtc(DateTimeOffset.UtcNow));
        await versionCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
