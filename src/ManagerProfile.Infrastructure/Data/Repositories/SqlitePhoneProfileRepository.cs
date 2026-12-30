using System.Text;
using System.Text.Json;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Validation;
using Microsoft.Data.Sqlite;

namespace ManagerProfile.Infrastructure.Data.Repositories;

public sealed class SqlitePhoneProfileRepository : IPhoneProfileRepository
{
    private static readonly JsonSerializerOptions BootstrapJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private const string SelectColumns = """
        p.Id, p.Name, p.OsType, p.ProviderId, p.RemoteDeviceId, p.GroupId, p.ProxyId,
        p.Notes, p.DataDirectory, p.DeviceSpecJson, p.Status,
        p.CreatedAtUtc, p.UpdatedAtUtc, p.LastStartedAtUtc,
        p.RamMode, p.BootstrapAppsJson, p.InstalledBootstrapAppsJson,
        p.NetworkMode, p.VpnProfileId, p.UseSimulatedSim
        """;

    private readonly SqliteConnectionFactory _connectionFactory;

    public SqlitePhoneProfileRepository(SqliteConnectionFactory connectionFactory)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        _connectionFactory = connectionFactory;
    }

    public async Task<PhoneProfile> CreateAsync(PhoneProfile phone, CancellationToken cancellationToken = default)
    {
        EntityValidator.ValidatePhoneProfile(phone);
        if (phone.Id == Guid.Empty)
        {
            phone.Id = Guid.NewGuid();
        }

        var now = DateTimeOffset.UtcNow;
        phone.CreatedAtUtc = now;
        phone.UpdatedAtUtc = now;

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using (var cmd = connection.CreateCommand())
            {
                cmd.Transaction = transaction;
                cmd.CommandText = """
                    INSERT INTO PhoneProfiles (
                        Id, Name, OsType, ProviderId, RemoteDeviceId, GroupId, ProxyId,
                        Notes, DataDirectory, DeviceSpecJson, Status,
                        CreatedAtUtc, UpdatedAtUtc, LastStartedAtUtc,
                        RamMode, BootstrapAppsJson, InstalledBootstrapAppsJson,
                        NetworkMode, VpnProfileId, UseSimulatedSim
                    ) VALUES (
                        $id, $name, $osType, $providerId, $remoteDeviceId, $groupId, $proxyId,
                        $notes, $dataDirectory, $deviceSpecJson, $status,
                        $createdAtUtc, $updatedAtUtc, $lastStartedAtUtc,
                        $ramMode, $bootstrapAppsJson, $installedBootstrapAppsJson,
                        $networkMode, $vpnProfileId, $useSimulatedSim
                    );
                    """;
                BindCommon(cmd, phone);
                cmd.Parameters.AddWithValue("$createdAtUtc", SqliteValueHelper.ToIsoUtc(phone.CreatedAtUtc));
                await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            if (phone.Tags is { Count: > 0 })
            {
                var distinctTags = phone.Tags.Distinct().ToArray();
                await WriteTagsCoreAsync(connection, transaction, phone.Id, distinctTags, cancellationToken).ConfigureAwait(false);
                phone.Tags = distinctTags;
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return phone;
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<PhoneProfile?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {SelectColumns} FROM PhoneProfiles p WHERE p.Id = $id;";
        cmd.Parameters.AddWithValue("$id", SqliteValueHelper.ToGuidString(id));

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var profile = Map(reader);
        profile.Tags = await GetTagIdsWithConnectionAsync(connection, profile.Id, cancellationToken).ConfigureAwait(false);
        return profile;
    }

    public Task<IReadOnlyList<PhoneProfile>> GetAllAsync(CancellationToken cancellationToken = default) =>
        QueryAsync(new PhoneQueryFilter(), cancellationToken);

    public async Task<IReadOnlyList<PhoneProfile>> QueryAsync(PhoneQueryFilter filter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);

        var sql = new StringBuilder($"SELECT {SelectColumns} FROM PhoneProfiles p");
        var clauses = new List<string>();

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();

        if (filter.OsType.HasValue)
        {
            clauses.Add("p.OsType = $osType");
            cmd.Parameters.AddWithValue("$osType", filter.OsType.Value.ToString());
        }

        if (filter.ProviderId.HasValue)
        {
            clauses.Add("p.ProviderId = $providerId");
            cmd.Parameters.AddWithValue("$providerId", SqliteValueHelper.ToGuidString(filter.ProviderId.Value));
        }

        if (filter.GroupId.HasValue)
        {
            clauses.Add("p.GroupId = $groupId");
            cmd.Parameters.AddWithValue("$groupId", SqliteValueHelper.ToGuidString(filter.GroupId.Value));
        }

        if (filter.Status.HasValue)
        {
            clauses.Add("p.Status = $status");
            cmd.Parameters.AddWithValue("$status", filter.Status.Value.ToString());
        }

        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var escaped = $"%{SqliteValueHelper.EscapeLikePattern(filter.Search.Trim())}%";
            clauses.Add("(p.Name LIKE $pattern ESCAPE '\\' OR COALESCE(p.Notes, '') LIKE $pattern ESCAPE '\\' OR COALESCE(p.RemoteDeviceId, '') LIKE $pattern ESCAPE '\\')");
            cmd.Parameters.AddWithValue("$pattern", escaped);
        }

        if (clauses.Count > 0)
        {
            sql.Append(" WHERE ");
            sql.Append(string.Join(" AND ", clauses));
        }

        sql.Append(" ORDER BY p.CreatedAtUtc DESC;");
        cmd.CommandText = sql.ToString();

        var results = new List<PhoneProfile>();
        await using (var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                results.Add(Map(reader));
            }
        }

        if (results.Count > 0)
        {
            var tagMap = await LoadTagsForPhonesAsync(connection, results.Select(r => r.Id), cancellationToken).ConfigureAwait(false);
            foreach (var profile in results)
            {
                profile.Tags = tagMap.TryGetValue(profile.Id, out var tags) ? tags : [];
            }
        }

        return results;
    }

    public async Task<bool> UpdateAsync(PhoneProfile phone, CancellationToken cancellationToken = default)
    {
        EntityValidator.ValidatePhoneProfile(phone);
        phone.UpdatedAtUtc = DateTimeOffset.UtcNow;

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            UPDATE PhoneProfiles
            SET Name = $name,
                OsType = $osType,
                ProviderId = $providerId,
                RemoteDeviceId = $remoteDeviceId,
                GroupId = $groupId,
                ProxyId = $proxyId,
                Notes = $notes,
                DataDirectory = $dataDirectory,
                DeviceSpecJson = $deviceSpecJson,
                Status = $status,
                UpdatedAtUtc = $updatedAtUtc,
                LastStartedAtUtc = $lastStartedAtUtc,
                RamMode = $ramMode,
                BootstrapAppsJson = $bootstrapAppsJson,
                InstalledBootstrapAppsJson = $installedBootstrapAppsJson,
                NetworkMode = $networkMode,
                VpnProfileId = $vpnProfileId,
                UseSimulatedSim = $useSimulatedSim
            WHERE Id = $id;
            """;
        BindCommon(cmd, phone);
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM PhoneProfiles WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$id", SqliteValueHelper.ToGuidString(id));
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    public async Task<IReadOnlyList<Guid>> GetTagIdsAsync(Guid phoneId, CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await GetTagIdsWithConnectionAsync(connection, phoneId, cancellationToken).ConfigureAwait(false);
    }

    public async Task SetTagsAsync(Guid phoneId, IEnumerable<Guid> tagIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tagIds);
        var distinctTagIds = tagIds.Distinct().ToArray();

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsurePhoneExistsAsync(connection, transaction, phoneId, cancellationToken).ConfigureAwait(false);
            await WriteTagsCoreAsync(connection, transaction, phoneId, distinctTagIds, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    public async Task AddTagAsync(Guid phoneId, Guid tagId, CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "INSERT OR IGNORE INTO PhoneProfileTags (PhoneProfileId, TagId) VALUES ($phoneId, $tagId);";
        cmd.Parameters.AddWithValue("$phoneId", SqliteValueHelper.ToGuidString(phoneId));
        cmd.Parameters.AddWithValue("$tagId", SqliteValueHelper.ToGuidString(tagId));
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> RemoveTagAsync(Guid phoneId, Guid tagId, CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM PhoneProfileTags WHERE PhoneProfileId = $phoneId AND TagId = $tagId;";
        cmd.Parameters.AddWithValue("$phoneId", SqliteValueHelper.ToGuidString(phoneId));
        cmd.Parameters.AddWithValue("$tagId", SqliteValueHelper.ToGuidString(tagId));
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    private static async Task EnsurePhoneExistsAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid phoneId,
        CancellationToken cancellationToken)
    {
        await using var existsCmd = connection.CreateCommand();
        existsCmd.Transaction = transaction;
        existsCmd.CommandText = "SELECT 1 FROM PhoneProfiles WHERE Id = $id LIMIT 1;";
        existsCmd.Parameters.AddWithValue("$id", SqliteValueHelper.ToGuidString(phoneId));
        if (await existsCmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is null)
        {
            throw new InvalidOperationException($"PhoneProfile '{phoneId}' does not exist.");
        }
    }

    private static async Task WriteTagsCoreAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid phoneId,
        Guid[] distinctTagIds,
        CancellationToken cancellationToken)
    {
        await using (var deleteCmd = connection.CreateCommand())
        {
            deleteCmd.Transaction = transaction;
            deleteCmd.CommandText = "DELETE FROM PhoneProfileTags WHERE PhoneProfileId = $phoneId;";
            deleteCmd.Parameters.AddWithValue("$phoneId", SqliteValueHelper.ToGuidString(phoneId));
            await deleteCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        if (distinctTagIds.Length == 0)
        {
            return;
        }

        await using var insertCmd = connection.CreateCommand();
        insertCmd.Transaction = transaction;
        insertCmd.CommandText = "INSERT INTO PhoneProfileTags (PhoneProfileId, TagId) VALUES ($phoneId, $tagId);";
        var phoneParam = insertCmd.Parameters.Add("$phoneId", SqliteType.Text);
        phoneParam.Value = SqliteValueHelper.ToGuidString(phoneId);
        var tagParam = insertCmd.Parameters.Add("$tagId", SqliteType.Text);

        foreach (var tagId in distinctTagIds)
        {
            tagParam.Value = SqliteValueHelper.ToGuidString(tagId);
            await insertCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<IReadOnlyList<Guid>> GetTagIdsWithConnectionAsync(
        SqliteConnection connection,
        Guid phoneId,
        CancellationToken cancellationToken)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT TagId FROM PhoneProfileTags WHERE PhoneProfileId = $phoneId ORDER BY TagId;";
        cmd.Parameters.AddWithValue("$phoneId", SqliteValueHelper.ToGuidString(phoneId));

        var results = new List<Guid>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(SqliteValueHelper.ParseGuid(reader.GetString(0)));
        }

        return results;
    }

    private static async Task<Dictionary<Guid, IReadOnlyList<Guid>>> LoadTagsForPhonesAsync(
        SqliteConnection connection,
        IEnumerable<Guid> phoneIds,
        CancellationToken cancellationToken)
    {
        var ids = phoneIds.Distinct().ToArray();
        var map = new Dictionary<Guid, List<Guid>>(ids.Length);
        await using var cmd = connection.CreateCommand();
        var placeholders = new string[ids.Length];
        for (var i = 0; i < ids.Length; i++)
        {
            var paramName = $"$p{i}";
            placeholders[i] = paramName;
            cmd.Parameters.AddWithValue(paramName, SqliteValueHelper.ToGuidString(ids[i]));
        }

        cmd.CommandText = $"""
            SELECT PhoneProfileId, TagId
            FROM PhoneProfileTags
            WHERE PhoneProfileId IN ({string.Join(", ", placeholders)})
            ORDER BY PhoneProfileId, TagId;
            """;

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var phoneId = SqliteValueHelper.ParseGuid(reader.GetString(0));
            var tagId = SqliteValueHelper.ParseGuid(reader.GetString(1));
            if (!map.TryGetValue(phoneId, out var list))
            {
                list = [];
                map[phoneId] = list;
            }

            list.Add(tagId);
        }

        return map.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<Guid>)kv.Value);
    }

    private static void BindCommon(SqliteCommand cmd, PhoneProfile phone)
    {
        cmd.Parameters.AddWithValue("$id", SqliteValueHelper.ToGuidString(phone.Id));
        cmd.Parameters.AddWithValue("$name", phone.Name.Trim());
        cmd.Parameters.AddWithValue("$osType", phone.OsType.ToString());
        cmd.Parameters.AddWithValue("$providerId", SqliteValueHelper.ToGuidString(phone.ProviderId));
        cmd.Parameters.AddWithValue("$remoteDeviceId", SqliteValueHelper.ToNullableParam(phone.RemoteDeviceId));
        cmd.Parameters.AddWithValue("$groupId", SqliteValueHelper.ToNullableGuidParam(phone.GroupId));
        cmd.Parameters.AddWithValue("$proxyId", SqliteValueHelper.ToNullableGuidParam(phone.ProxyId));
        cmd.Parameters.AddWithValue("$notes", SqliteValueHelper.ToNullableParam(phone.Notes));
        cmd.Parameters.AddWithValue("$dataDirectory", phone.DataDirectory);
        cmd.Parameters.AddWithValue("$deviceSpecJson", phone.DeviceSpec is null ? "{}" : phone.DeviceSpec.ToJson());
        cmd.Parameters.AddWithValue("$status", phone.Status.ToString());
        cmd.Parameters.AddWithValue("$updatedAtUtc", SqliteValueHelper.ToIsoUtc(phone.UpdatedAtUtc));
        cmd.Parameters.AddWithValue("$lastStartedAtUtc", SqliteValueHelper.ToNullableIsoUtcParam(phone.LastStartedAtUtc));
        cmd.Parameters.AddWithValue("$ramMode", (int)phone.RamMode);
        cmd.Parameters.AddWithValue("$bootstrapAppsJson", JsonSerializer.Serialize(phone.BootstrapApps ?? [], BootstrapJsonOptions));
        cmd.Parameters.AddWithValue("$installedBootstrapAppsJson", JsonSerializer.Serialize(phone.InstalledBootstrapApps ?? [], BootstrapJsonOptions));
        cmd.Parameters.AddWithValue("$networkMode", (int)phone.NetworkMode);
        cmd.Parameters.AddWithValue("$vpnProfileId", SqliteValueHelper.ToNullableGuidParam(phone.VpnProfileId));
        cmd.Parameters.AddWithValue("$useSimulatedSim", phone.UseSimulatedSim ? 1 : 0);
    }

    private static PhoneProfile Map(SqliteDataReader reader)
    {
        var specJson = reader.GetString(9);
        MobileDeviceSpec spec;
        try
        {
            spec = string.IsNullOrWhiteSpace(specJson) || specJson.Trim() == "{}"
                ? new MobileDeviceSpec()
                : MobileDeviceSpec.FromJson(specJson);
        }
        catch
        {
            spec = new MobileDeviceSpec();
        }

        var proxyId = SqliteValueHelper.GetNullableGuid(reader, 6);
        var rawNetworkMode = reader.GetInt32(17);
        var networkMode = Enum.IsDefined((ProfileNetworkMode)rawNetworkMode)
            ? (ProfileNetworkMode)rawNetworkMode
            : (proxyId.HasValue ? ProfileNetworkMode.Proxy : ProfileNetworkMode.Direct);

        return new PhoneProfile
        {
            Id = SqliteValueHelper.ParseGuid(reader.GetString(0)),
            Name = reader.GetString(1),
            OsType = SqliteValueHelper.ParseEnum<PhoneOsType>(reader.GetString(2), "OsType"),
            ProviderId = SqliteValueHelper.ParseGuid(reader.GetString(3)),
            RemoteDeviceId = SqliteValueHelper.GetNullableString(reader, 4),
            GroupId = SqliteValueHelper.GetNullableGuid(reader, 5),
            ProxyId = proxyId,
            Notes = SqliteValueHelper.GetNullableString(reader, 7),
            DataDirectory = reader.GetString(8),
            DeviceSpec = spec,
            Status = SqliteValueHelper.ParseEnum<PhoneStatus>(reader.GetString(10), "Status"),
            CreatedAtUtc = SqliteValueHelper.ParseIsoUtc(reader.GetString(11)),
            UpdatedAtUtc = SqliteValueHelper.ParseIsoUtc(reader.GetString(12)),
            LastStartedAtUtc = SqliteValueHelper.GetNullableIsoUtc(reader, 13),
            RamMode = Enum.IsDefined((PhoneRamOptimizationMode)reader.GetInt32(14))
                ? (PhoneRamOptimizationMode)reader.GetInt32(14)
                : PhoneRamOptimizationMode.Balanced,
            BootstrapApps = DeserializeList<PhoneBootstrapAppSelection>(reader.GetString(15)),
            InstalledBootstrapApps = DeserializeList<PhoneBootstrapInstallRecord>(reader.GetString(16)),
            NetworkMode = networkMode,
            VpnProfileId = SqliteValueHelper.GetNullableGuid(reader, 18),
            UseSimulatedSim = reader.GetInt32(19) != 0,
        };
    }

    private static List<T> DeserializeList<T>(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || string.Equals(json.Trim(), "[]", StringComparison.Ordinal))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<T>>(json, BootstrapJsonOptions) ?? [];
        }
        catch
        {
            return [];
        }
    }
}
