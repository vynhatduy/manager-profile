using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Security;
using ManagerProfile.Core.Validation;
using Microsoft.Data.Sqlite;

namespace ManagerProfile.Infrastructure.Data.Repositories;

public sealed class SqliteVpnProfileRepository : IVpnProfileRepository
{
    private const string SelectColumns = """
        Id, Name, Protocol, RawConfigOrUri, ServerAddress, ServerPort,
        CountryCode, Timezone, Locale, LastCheckedIp, LatencyMs,
        Status, Notes, CreatedAtUtc, UpdatedAtUtc, ProviderId, ExternalId
        """;

    private readonly SqliteConnectionFactory _connectionFactory;
    private readonly ISecretProtector? _secretProtector;

    public SqliteVpnProfileRepository(
        SqliteConnectionFactory connectionFactory,
        ISecretProtector? secretProtector = null)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        _connectionFactory = connectionFactory;
        _secretProtector = secretProtector;
    }

    public async Task<VpnProfile> CreateAsync(VpnProfile vpnProfile, CancellationToken cancellationToken = default)
    {
        EntityValidator.ValidateVpnProfile(vpnProfile);
        if (vpnProfile.Id == Guid.Empty)
        {
            vpnProfile.Id = Guid.NewGuid();
        }

        var now = DateTimeOffset.UtcNow;
        vpnProfile.CreatedAtUtc = now;
        vpnProfile.UpdatedAtUtc = now;

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO VpnProfiles (
                Id, Name, Protocol, RawConfigOrUri, ServerAddress, ServerPort,
                CountryCode, Timezone, Locale, LastCheckedIp, LatencyMs,
                Status, Notes, CreatedAtUtc, UpdatedAtUtc, ProviderId, ExternalId
            ) VALUES (
                $id, $name, $protocol, $rawConfigOrUri, $serverAddress, $serverPort,
                $countryCode, $timezone, $locale, $lastCheckedIp, $latencyMs,
                $status, $notes, $createdAtUtc, $updatedAtUtc, $providerId, $externalId
            );
            """;
        BindCommon(cmd, vpnProfile);
        cmd.Parameters.AddWithValue("$createdAtUtc", SqliteValueHelper.ToIsoUtc(vpnProfile.CreatedAtUtc));
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return vpnProfile;
    }

    public async Task<VpnProfile?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {SelectColumns} FROM VpnProfiles WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$id", SqliteValueHelper.ToGuidString(id));

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Map(reader) : null;
    }

    public async Task<IReadOnlyList<VpnProfile>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {SelectColumns} FROM VpnProfiles ORDER BY CreatedAtUtc DESC;";
        return await ReadListAsync(cmd, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> UpdateAsync(VpnProfile vpnProfile, CancellationToken cancellationToken = default)
    {
        EntityValidator.ValidateVpnProfile(vpnProfile);
        vpnProfile.UpdatedAtUtc = DateTimeOffset.UtcNow;

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            UPDATE VpnProfiles
            SET Name = $name,
                Protocol = $protocol,
                RawConfigOrUri = $rawConfigOrUri,
                ServerAddress = $serverAddress,
                ServerPort = $serverPort,
                CountryCode = $countryCode,
                Timezone = $timezone,
                Locale = $locale,
                LastCheckedIp = $lastCheckedIp,
                LatencyMs = $latencyMs,
                Status = $status,
                Notes = $notes,
                UpdatedAtUtc = $updatedAtUtc,
                ProviderId = $providerId,
                ExternalId = $externalId
            WHERE Id = $id;
            """;
        BindCommon(cmd, vpnProfile);
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var idStr = SqliteValueHelper.ToGuidString(id);
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using (var runningCmd = connection.CreateCommand())
            {
                runningCmd.Transaction = transaction;
                runningCmd.CommandText = """
                    SELECT COUNT(*)
                    FROM Profiles
                    WHERE VpnProfileId = $id
                      AND DeletedAtUtc IS NULL
                      AND Status = 'Running';
                    """;
                runningCmd.Parameters.AddWithValue("$id", idStr);
                var runningCount = Convert.ToInt64(await runningCmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
                if (runningCount > 0)
                {
                    throw new InvalidOperationException(
                        $"Không thể xóa cấu hình VPN vì đang có {runningCount} hồ sơ đang chạy sử dụng nó. Hãy dừng hồ sơ trước.");
                }
            }

            await using (var runningPhoneCmd = connection.CreateCommand())
            {
                runningPhoneCmd.Transaction = transaction;
                runningPhoneCmd.CommandText = """
                    SELECT COUNT(*)
                    FROM PhoneProfiles
                    WHERE VpnProfileId = $id
                      AND Status = 'Running';
                    """;
                runningPhoneCmd.Parameters.AddWithValue("$id", idStr);
                var runningPhoneCount = Convert.ToInt64(await runningPhoneCmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
                if (runningPhoneCount > 0)
                {
                    throw new InvalidOperationException(
                        $"Không thể xóa cấu hình VPN vì đang có {runningPhoneCount} Cloud Phone đang chạy sử dụng nó. Hãy dừng thiết bị trước.");
                }
            }

            var nowIso = SqliteValueHelper.ToIsoUtc(DateTimeOffset.UtcNow);
            await using (var detachCmd = connection.CreateCommand())
            {
                detachCmd.Transaction = transaction;
                detachCmd.CommandText = """
                    UPDATE Profiles
                    SET VpnProfileId = NULL,
                        NetworkMode = CASE WHEN NetworkMode = 2 THEN 0 ELSE NetworkMode END,
                        UpdatedAt = $now
                    WHERE VpnProfileId = $id;
                    """;
                detachCmd.Parameters.AddWithValue("$id", idStr);
                detachCmd.Parameters.AddWithValue("$now", nowIso);
                await detachCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using (var detachPhoneCmd = connection.CreateCommand())
            {
                detachPhoneCmd.Transaction = transaction;
                detachPhoneCmd.CommandText = """
                    UPDATE PhoneProfiles
                    SET VpnProfileId = NULL,
                        NetworkMode = CASE WHEN NetworkMode = 2 THEN 0 ELSE NetworkMode END,
                        UpdatedAtUtc = $now
                    WHERE VpnProfileId = $id;
                    """;
                detachPhoneCmd.Parameters.AddWithValue("$id", idStr);
                detachPhoneCmd.Parameters.AddWithValue("$now", nowIso);
                await detachPhoneCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            int deleted;
            await using (var deleteCmd = connection.CreateCommand())
            {
                deleteCmd.Transaction = transaction;
                deleteCmd.CommandText = "DELETE FROM VpnProfiles WHERE Id = $id;";
                deleteCmd.Parameters.AddWithValue("$id", idStr);
                deleted = await deleteCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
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

    public async Task<IReadOnlyDictionary<Guid, int>> GetUsageCountsAsync(CancellationToken cancellationToken = default)
    {
        var counts = new Dictionary<Guid, int>();
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT VpnProfileId, COUNT(*)
            FROM (
                SELECT VpnProfileId FROM Profiles
                WHERE VpnProfileId IS NOT NULL
                  AND DeletedAtUtc IS NULL
                UNION ALL
                SELECT VpnProfileId FROM PhoneProfiles
                WHERE VpnProfileId IS NOT NULL
            )
            GROUP BY VpnProfileId;
            """;
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var vpnId = SqliteValueHelper.ParseGuid(reader.GetString(0));
            counts[vpnId] = Convert.ToInt32(reader.GetInt64(1));
        }

        return counts;
    }

    public async Task<(VpnProfile Profile, bool Inserted)> UpsertByExternalIdAsync(
        VpnProfile vpnProfile,
        CancellationToken cancellationToken = default)
    {
        EntityValidator.ValidateVpnProfile(vpnProfile);
        if (!vpnProfile.ProviderId.HasValue || string.IsNullOrWhiteSpace(vpnProfile.ExternalId))
        {
            var created = await CreateAsync(vpnProfile, cancellationToken).ConfigureAwait(false);
            return (created, true);
        }

        var normalizedExternalId = vpnProfile.ExternalId.Trim();
        vpnProfile.ExternalId = normalizedExternalId;

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var findCmd = connection.CreateCommand();
        findCmd.CommandText = $"""
            SELECT {SelectColumns}
            FROM VpnProfiles
            WHERE ProviderId = $providerId AND ExternalId = $externalId
            LIMIT 1;
            """;
        findCmd.Parameters.AddWithValue("$providerId", SqliteValueHelper.ToGuidString(vpnProfile.ProviderId.Value));
        findCmd.Parameters.AddWithValue("$externalId", normalizedExternalId);

        VpnProfile? existing = null;
        await using (var reader = await findCmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                existing = Map(reader);
            }
        }

        if (existing is not null)
        {
            existing.Name = vpnProfile.Name.Trim();
            existing.Protocol = vpnProfile.Protocol;
            existing.RawConfigOrUri = vpnProfile.RawConfigOrUri;
            existing.ServerAddress = vpnProfile.ServerAddress.Trim();
            existing.ServerPort = vpnProfile.ServerPort;
            existing.Notes = vpnProfile.Notes ?? existing.Notes;
            await UpdateAsync(existing, cancellationToken).ConfigureAwait(false);
            return (existing, false);
        }

        var inserted = await CreateAsync(vpnProfile, cancellationToken).ConfigureAwait(false);
        return (inserted, true);
    }

    private void BindCommon(SqliteCommand cmd, VpnProfile vpn)
    {
        var rawToStore = !string.IsNullOrEmpty(vpn.RawConfigOrUri) && _secretProtector is not null
            ? _secretProtector.Protect(vpn.RawConfigOrUri)
            : vpn.RawConfigOrUri;

        cmd.Parameters.AddWithValue("$id", SqliteValueHelper.ToGuidString(vpn.Id));
        cmd.Parameters.AddWithValue("$name", vpn.Name.Trim());
        cmd.Parameters.AddWithValue("$protocol", vpn.Protocol.ToString());
        cmd.Parameters.AddWithValue("$rawConfigOrUri", rawToStore);
        cmd.Parameters.AddWithValue("$serverAddress", vpn.ServerAddress.Trim());
        cmd.Parameters.AddWithValue("$serverPort", vpn.ServerPort);
        cmd.Parameters.AddWithValue("$countryCode", SqliteValueHelper.ToNullableParam(vpn.CountryCode));
        cmd.Parameters.AddWithValue("$timezone", SqliteValueHelper.ToNullableParam(vpn.Timezone));
        cmd.Parameters.AddWithValue("$locale", SqliteValueHelper.ToNullableParam(vpn.Locale));
        cmd.Parameters.AddWithValue("$lastCheckedIp", SqliteValueHelper.ToNullableParam(vpn.LastCheckedIp));
        cmd.Parameters.AddWithValue("$latencyMs", SqliteValueHelper.ToNullableIntParam(vpn.LatencyMs));
        cmd.Parameters.AddWithValue("$status", vpn.Status.ToString());
        cmd.Parameters.AddWithValue("$notes", SqliteValueHelper.ToNullableParam(vpn.Notes));
        cmd.Parameters.AddWithValue("$updatedAtUtc", SqliteValueHelper.ToIsoUtc(vpn.UpdatedAtUtc));
        cmd.Parameters.AddWithValue("$providerId", SqliteValueHelper.ToNullableGuidParam(vpn.ProviderId));
        cmd.Parameters.AddWithValue("$externalId", SqliteValueHelper.ToNullableParam(string.IsNullOrWhiteSpace(vpn.ExternalId) ? null : vpn.ExternalId.Trim()));
    }

    private async Task<IReadOnlyList<VpnProfile>> ReadListAsync(SqliteCommand cmd, CancellationToken cancellationToken)
    {
        var results = new List<VpnProfile>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(Map(reader));
        }

        return results;
    }

    private VpnProfile Map(SqliteDataReader reader)
    {
        var storedRaw = reader.GetString(3);
        var rawConfig = !string.IsNullOrEmpty(storedRaw) && _secretProtector is not null
            ? _secretProtector.Unprotect(storedRaw)
            : storedRaw;

        return new VpnProfile
        {
            Id = SqliteValueHelper.ParseGuid(reader.GetString(0)),
            Name = reader.GetString(1),
            Protocol = SqliteValueHelper.ParseEnum<VpnProtocolType>(reader.GetString(2), "Protocol"),
            RawConfigOrUri = rawConfig,
            ServerAddress = reader.GetString(4),
            ServerPort = reader.GetInt32(5),
            CountryCode = SqliteValueHelper.GetNullableString(reader, 6),
            Timezone = SqliteValueHelper.GetNullableString(reader, 7),
            Locale = SqliteValueHelper.GetNullableString(reader, 8),
            LastCheckedIp = SqliteValueHelper.GetNullableString(reader, 9),
            LatencyMs = SqliteValueHelper.GetNullableInt(reader, 10),
            Status = SqliteValueHelper.ParseEnum<VpnStatus>(reader.GetString(11), "Status"),
            Notes = SqliteValueHelper.GetNullableString(reader, 12),
            CreatedAtUtc = SqliteValueHelper.ParseIsoUtc(reader.GetString(13)),
            UpdatedAtUtc = SqliteValueHelper.ParseIsoUtc(reader.GetString(14)),
            ProviderId = SqliteValueHelper.GetNullableGuid(reader, 15),
            ExternalId = SqliteValueHelper.GetNullableString(reader, 16),
        };
    }
}
