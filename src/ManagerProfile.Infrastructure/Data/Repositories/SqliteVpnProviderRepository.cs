using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Security;
using ManagerProfile.Core.Validation;
using Microsoft.Data.Sqlite;

namespace ManagerProfile.Infrastructure.Data.Repositories;

public sealed class SqliteVpnProviderRepository : IVpnProviderRepository
{
    private const string SelectColumns = """
        Id, Name, ProviderType, SubscriptionUrl, ApiKeyOrToken,
        AutoSyncEnabled, LastSyncedAtUtc, LastSyncStatus, SyncedCount,
        CreatedAtUtc, UpdatedAtUtc
        """;

    private readonly SqliteConnectionFactory _connectionFactory;
    private readonly ISecretProtector? _secretProtector;

    public SqliteVpnProviderRepository(
        SqliteConnectionFactory connectionFactory,
        ISecretProtector? secretProtector = null)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        _connectionFactory = connectionFactory;
        _secretProtector = secretProtector;
    }

    public async Task<VpnProvider> CreateAsync(VpnProvider provider, CancellationToken cancellationToken = default)
    {
        EntityValidator.ValidateVpnProvider(provider);
        if (provider.Id == Guid.Empty)
        {
            provider.Id = Guid.NewGuid();
        }

        var now = DateTimeOffset.UtcNow;
        provider.CreatedAtUtc = now;
        provider.UpdatedAtUtc = now;

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO VpnProviders (
                Id, Name, ProviderType, SubscriptionUrl, ApiKeyOrToken,
                AutoSyncEnabled, LastSyncedAtUtc, LastSyncStatus, SyncedCount,
                CreatedAtUtc, UpdatedAtUtc
            ) VALUES (
                $id, $name, $providerType, $subscriptionUrl, $apiKeyOrToken,
                $autoSyncEnabled, $lastSyncedAtUtc, $lastSyncStatus, $syncedCount,
                $createdAtUtc, $updatedAtUtc
            );
            """;
        BindCommon(cmd, provider);
        cmd.Parameters.AddWithValue("$createdAtUtc", SqliteValueHelper.ToIsoUtc(provider.CreatedAtUtc));
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return provider;
    }

    public async Task<VpnProvider?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {SelectColumns} FROM VpnProviders WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$id", SqliteValueHelper.ToGuidString(id));

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Map(reader) : null;
    }

    public async Task<IReadOnlyList<VpnProvider>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {SelectColumns} FROM VpnProviders ORDER BY CreatedAtUtc DESC;";

        var results = new List<VpnProvider>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(Map(reader));
        }

        return results;
    }

    public async Task<bool> UpdateAsync(VpnProvider provider, CancellationToken cancellationToken = default)
    {
        EntityValidator.ValidateVpnProvider(provider);
        provider.UpdatedAtUtc = DateTimeOffset.UtcNow;

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            UPDATE VpnProviders
            SET Name = $name,
                ProviderType = $providerType,
                SubscriptionUrl = $subscriptionUrl,
                ApiKeyOrToken = $apiKeyOrToken,
                AutoSyncEnabled = $autoSyncEnabled,
                LastSyncedAtUtc = $lastSyncedAtUtc,
                LastSyncStatus = $lastSyncStatus,
                SyncedCount = $syncedCount,
                UpdatedAtUtc = $updatedAtUtc
            WHERE Id = $id;
            """;
        BindCommon(cmd, provider);
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    public async Task<bool> DeleteAsync(Guid id, bool deleteVpnProfiles = false, CancellationToken cancellationToken = default)
    {
        var idStr = SqliteValueHelper.ToGuidString(id);
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var hasRunning = false;
            if (deleteVpnProfiles)
            {
                await using var runningCmd = connection.CreateCommand();
                runningCmd.Transaction = transaction;
                runningCmd.CommandText = """
                    SELECT COUNT(*)
                    FROM Profiles p
                    INNER JOIN VpnProfiles v ON v.Id = p.VpnProfileId
                    WHERE v.ProviderId = $id
                      AND p.DeletedAtUtc IS NULL
                      AND p.Status = 'Running';
                    """;
                runningCmd.Parameters.AddWithValue("$id", idStr);
                hasRunning = Convert.ToInt64(await runningCmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)) > 0;
            }

            if (deleteVpnProfiles && !hasRunning)
            {
                await using (var detachProfilesCmd = connection.CreateCommand())
                {
                    detachProfilesCmd.Transaction = transaction;
                    detachProfilesCmd.CommandText = """
                        UPDATE Profiles
                        SET VpnProfileId = NULL,
                            NetworkMode = CASE WHEN NetworkMode = 2 THEN 0 ELSE NetworkMode END,
                            UpdatedAt = $now
                        WHERE VpnProfileId IN (SELECT Id FROM VpnProfiles WHERE ProviderId = $id);
                        """;
                    detachProfilesCmd.Parameters.AddWithValue("$id", idStr);
                    detachProfilesCmd.Parameters.AddWithValue("$now", SqliteValueHelper.ToIsoUtc(DateTimeOffset.UtcNow));
                    await detachProfilesCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }

                await using (var delVpnsCmd = connection.CreateCommand())
                {
                    delVpnsCmd.Transaction = transaction;
                    delVpnsCmd.CommandText = "DELETE FROM VpnProfiles WHERE ProviderId = $id;";
                    delVpnsCmd.Parameters.AddWithValue("$id", idStr);
                    await delVpnsCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            else
            {
                // Preserve VPN entries (default behavior or when a profile is actively running).
                await using var unlinkCmd = connection.CreateCommand();
                unlinkCmd.Transaction = transaction;
                unlinkCmd.CommandText = """
                    UPDATE VpnProfiles
                    SET ProviderId = NULL,
                        UpdatedAtUtc = $now
                    WHERE ProviderId = $id;
                    """;
                unlinkCmd.Parameters.AddWithValue("$id", idStr);
                unlinkCmd.Parameters.AddWithValue("$now", SqliteValueHelper.ToIsoUtc(DateTimeOffset.UtcNow));
                await unlinkCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            int deleted;
            await using (var delProviderCmd = connection.CreateCommand())
            {
                delProviderCmd.Transaction = transaction;
                delProviderCmd.CommandText = "DELETE FROM VpnProviders WHERE Id = $id;";
                delProviderCmd.Parameters.AddWithValue("$id", idStr);
                deleted = await delProviderCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return deleted > 0;
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    private void BindCommon(SqliteCommand cmd, VpnProvider provider)
    {
        var subToStore = !string.IsNullOrWhiteSpace(provider.SubscriptionUrl) && _secretProtector is not null
            ? _secretProtector.Protect(provider.SubscriptionUrl.Trim())
            : string.IsNullOrWhiteSpace(provider.SubscriptionUrl) ? null : provider.SubscriptionUrl.Trim();

        var tokenToStore = !string.IsNullOrEmpty(provider.ApiKeyOrToken) && _secretProtector is not null
            ? _secretProtector.Protect(provider.ApiKeyOrToken)
            : string.IsNullOrEmpty(provider.ApiKeyOrToken) ? null : provider.ApiKeyOrToken;

        cmd.Parameters.AddWithValue("$id", SqliteValueHelper.ToGuidString(provider.Id));
        cmd.Parameters.AddWithValue("$name", provider.Name.Trim());
        cmd.Parameters.AddWithValue("$providerType", provider.ProviderType.ToString());
        cmd.Parameters.AddWithValue("$subscriptionUrl", SqliteValueHelper.ToNullableParam(subToStore));
        cmd.Parameters.AddWithValue("$apiKeyOrToken", SqliteValueHelper.ToNullableParam(tokenToStore));
        cmd.Parameters.AddWithValue("$autoSyncEnabled", provider.AutoSyncEnabled ? 1 : 0);
        cmd.Parameters.AddWithValue("$lastSyncedAtUtc", SqliteValueHelper.ToNullableIsoUtcParam(provider.LastSyncedAtUtc));
        cmd.Parameters.AddWithValue("$lastSyncStatus", SqliteValueHelper.ToNullableParam(provider.LastSyncStatus));
        cmd.Parameters.AddWithValue("$syncedCount", provider.SyncedCount);
        cmd.Parameters.AddWithValue("$updatedAtUtc", SqliteValueHelper.ToIsoUtc(provider.UpdatedAtUtc));
    }

    private VpnProvider Map(SqliteDataReader reader)
    {
        var rawSub = SqliteValueHelper.GetNullableString(reader, 3);
        var rawToken = SqliteValueHelper.GetNullableString(reader, 4);

        return new VpnProvider
        {
            Id = SqliteValueHelper.ParseGuid(reader.GetString(0)),
            Name = reader.GetString(1),
            ProviderType = SqliteValueHelper.ParseEnum<VpnProviderType>(reader.GetString(2), "ProviderType"),
            SubscriptionUrl = !string.IsNullOrEmpty(rawSub) && _secretProtector is not null
                ? _secretProtector.Unprotect(rawSub)
                : rawSub,
            ApiKeyOrToken = !string.IsNullOrEmpty(rawToken) && _secretProtector is not null
                ? _secretProtector.Unprotect(rawToken)
                : rawToken,
            AutoSyncEnabled = reader.GetInt32(5) != 0,
            LastSyncedAtUtc = SqliteValueHelper.GetNullableIsoUtc(reader, 6),
            LastSyncStatus = SqliteValueHelper.GetNullableString(reader, 7),
            SyncedCount = reader.GetInt32(8),
            CreatedAtUtc = SqliteValueHelper.ParseIsoUtc(reader.GetString(9)),
            UpdatedAtUtc = SqliteValueHelper.ParseIsoUtc(reader.GetString(10)),
        };
    }
}
