using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Validation;
using Microsoft.Data.Sqlite;

namespace ManagerProfile.Infrastructure.Data.Repositories;

public sealed class SqliteProfileRepository : IProfileRepository
{
    private const string SelectColumns = """
        p.Id, p.Name, p.GroupId, p.ProxyId, p.BrowserCoreId, p.BrowserEngine,
        p.UserDataDir, p.FingerprintSeed, p.FingerprintJson, p.ResourceLimitJson, p.ExtensionIdsJson,
        p.StartupUrl, p.StartupUrlsJson, p.Notes, p.Status, p.LastStartedAt, p.LastStoppedAt,
        p.DeletedAtUtc, p.CreatedAt, p.UpdatedAt, p.NetworkMode, p.VpnProfileId
        """;

    private readonly SqliteConnectionFactory _connectionFactory;

    public SqliteProfileRepository(SqliteConnectionFactory connectionFactory)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        _connectionFactory = connectionFactory;
    }

    public async Task<Profile> CreateAsync(Profile profile, CancellationToken cancellationToken = default)
    {
        EntityValidator.ValidateProfile(profile);
        if (profile.Id == Guid.Empty)
        {
            profile.Id = Guid.NewGuid();
        }

        var now = DateTimeOffset.UtcNow;
        profile.CreatedAt = now;
        profile.UpdatedAt = now;

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO Profiles (
                Id, Name, GroupId, ProxyId, BrowserCoreId, BrowserEngine,
                UserDataDir, FingerprintSeed, FingerprintJson, ResourceLimitJson, ExtensionIdsJson,
                StartupUrl, StartupUrlsJson, Notes, Status, LastStartedAt, LastStoppedAt,
                DeletedAtUtc, CreatedAt, UpdatedAt, NetworkMode, VpnProfileId
            ) VALUES (
                $id, $name, $groupId, $proxyId, $browserCoreId, $browserEngine,
                $userDataDir, $fingerprintSeed, $fingerprintJson, $resourceLimitJson, $extensionIdsJson,
                $startupUrl, $startupUrlsJson, $notes, $status, $lastStartedAt, $lastStoppedAt,
                $deletedAtUtc, $createdAt, $updatedAt, $networkMode, $vpnProfileId
            );
            """;
        BindCommon(cmd, profile);
        cmd.Parameters.AddWithValue("$createdAt", SqliteValueHelper.ToIsoUtc(profile.CreatedAt));
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return profile;
    }

    public async Task<Profile?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {SelectColumns} FROM Profiles p WHERE p.Id = $id;";
        cmd.Parameters.AddWithValue("$id", SqliteValueHelper.ToGuidString(id));

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Map(reader) : null;
    }

    public async Task<IReadOnlyList<Profile>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {SelectColumns} FROM Profiles p WHERE p.DeletedAtUtc IS NULL ORDER BY p.CreatedAt DESC;";
        return await ReadListAsync(cmd, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<Profile>> GetByGroupAsync(Guid groupId, CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {SelectColumns} FROM Profiles p WHERE p.GroupId = $groupId AND p.DeletedAtUtc IS NULL ORDER BY p.Name COLLATE NOCASE;";
        cmd.Parameters.AddWithValue("$groupId", SqliteValueHelper.ToGuidString(groupId));
        return await ReadListAsync(cmd, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<Profile>> GetByTagAsync(Guid tagId, CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"""
            SELECT {SelectColumns}
            FROM Profiles p
            INNER JOIN ProfileTags pt ON pt.ProfileId = p.Id
            WHERE pt.TagId = $tagId AND p.DeletedAtUtc IS NULL
            ORDER BY p.Name COLLATE NOCASE;
            """;
        cmd.Parameters.AddWithValue("$tagId", SqliteValueHelper.ToGuidString(tagId));
        return await ReadListAsync(cmd, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<Profile>> GetByEngineAsync(BrowserEngineType engineType, CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {SelectColumns} FROM Profiles p WHERE p.BrowserEngine = $engine AND p.DeletedAtUtc IS NULL ORDER BY p.Name COLLATE NOCASE;";
        cmd.Parameters.AddWithValue("$engine", engineType.ToString());
        return await ReadListAsync(cmd, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<Profile>> GetByStatusAsync(ProfileStatus status, CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {SelectColumns} FROM Profiles p WHERE p.Status = $status AND p.DeletedAtUtc IS NULL ORDER BY p.Name COLLATE NOCASE;";
        cmd.Parameters.AddWithValue("$status", status.ToString());
        return await ReadListAsync(cmd, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<Profile>> SearchAsync(string query, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return await GetAllAsync(cancellationToken).ConfigureAwait(false);
        }

        var escaped = $"%{SqliteValueHelper.EscapeLikePattern(query.Trim())}%";
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"""
            SELECT {SelectColumns}
            FROM Profiles p
            WHERE p.DeletedAtUtc IS NULL
              AND (p.Name LIKE $pattern ESCAPE '\'
                   OR COALESCE(p.Notes, '') LIKE $pattern ESCAPE '\')
            ORDER BY p.Name COLLATE NOCASE;
            """;
        cmd.Parameters.AddWithValue("$pattern", escaped);
        return await ReadListAsync(cmd, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> UpdateAsync(Profile profile, CancellationToken cancellationToken = default)
    {
        EntityValidator.ValidateProfile(profile);
        profile.UpdatedAt = DateTimeOffset.UtcNow;

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            UPDATE Profiles
            SET Name = $name,
                GroupId = $groupId,
                ProxyId = $proxyId,
                BrowserCoreId = $browserCoreId,
                BrowserEngine = $browserEngine,
                UserDataDir = $userDataDir,
                FingerprintSeed = $fingerprintSeed,
                FingerprintJson = $fingerprintJson,
                ResourceLimitJson = $resourceLimitJson,
                ExtensionIdsJson = $extensionIdsJson,
                StartupUrl = $startupUrl,
                StartupUrlsJson = $startupUrlsJson,
                Notes = $notes,
                Status = $status,
                LastStartedAt = $lastStartedAt,
                LastStoppedAt = $lastStoppedAt,
                DeletedAtUtc = $deletedAtUtc,
                UpdatedAt = $updatedAt,
                NetworkMode = $networkMode,
                VpnProfileId = $vpnProfileId
            WHERE Id = $id;
            """;
        BindCommon(cmd, profile);
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default) =>
        HardDeleteAsync(id, cancellationToken);

    public async Task<bool> SoftDeleteAsync(Guid id, DateTime deletedAtUtc, CancellationToken cancellationToken = default)
    {
        var utc = NormalizeUtc(deletedAtUtc);
        var now = DateTimeOffset.UtcNow;

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            UPDATE Profiles
            SET DeletedAtUtc = $deletedAtUtc,
                Status = 'Stopped',
                UpdatedAt = $updatedAt
            WHERE Id = $id AND DeletedAtUtc IS NULL;
            """;
        cmd.Parameters.AddWithValue("$id", SqliteValueHelper.ToGuidString(id));
        cmd.Parameters.AddWithValue("$deletedAtUtc", SqliteValueHelper.ToIsoUtc(utc));
        cmd.Parameters.AddWithValue("$updatedAt", SqliteValueHelper.ToIsoUtc(now));
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    public async Task<bool> RestoreAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            UPDATE Profiles
            SET DeletedAtUtc = NULL,
                UpdatedAt = $updatedAt
            WHERE Id = $id AND DeletedAtUtc IS NOT NULL;
            """;
        cmd.Parameters.AddWithValue("$id", SqliteValueHelper.ToGuidString(id));
        cmd.Parameters.AddWithValue("$updatedAt", SqliteValueHelper.ToIsoUtc(now));
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    public async Task<IReadOnlyList<Profile>> GetDeletedAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {SelectColumns} FROM Profiles p WHERE p.DeletedAtUtc IS NOT NULL ORDER BY p.DeletedAtUtc DESC;";
        return await ReadListAsync(cmd, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<Profile>> PurgeExpiredTrashAsync(DateTime cutoffUtc, CancellationToken cancellationToken = default)
    {
        var cutoffIso = SqliteValueHelper.ToIsoUtc(NormalizeUtc(cutoffUtc));

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var selectCmd = connection.CreateCommand();
            selectCmd.Transaction = transaction;
            selectCmd.CommandText = $"""
                SELECT {SelectColumns}
                FROM Profiles p
                WHERE p.DeletedAtUtc IS NOT NULL AND p.DeletedAtUtc <= $cutoffUtc;
                """;
            selectCmd.Parameters.AddWithValue("$cutoffUtc", cutoffIso);
            var expired = await ReadListAsync(selectCmd, cancellationToken).ConfigureAwait(false);

            if (expired.Count > 0)
            {
                await using var deleteCmd = connection.CreateCommand();
                deleteCmd.Transaction = transaction;
                deleteCmd.CommandText = """
                    DELETE FROM Profiles
                    WHERE DeletedAtUtc IS NOT NULL AND DeletedAtUtc <= $cutoffUtc;
                    """;
                deleteCmd.Parameters.AddWithValue("$cutoffUtc", cutoffIso);
                await deleteCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return expired;
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<bool> HardDeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM Profiles WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$id", SqliteValueHelper.ToGuidString(id));
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    public async Task<IReadOnlyList<Guid>> GetTagIdsAsync(Guid profileId, CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT TagId FROM ProfileTags WHERE ProfileId = $profileId ORDER BY TagId;";
        cmd.Parameters.AddWithValue("$profileId", SqliteValueHelper.ToGuidString(profileId));

        var results = new List<Guid>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(SqliteValueHelper.ParseGuid(reader.GetString(0)));
        }

        return results;
    }

    public async Task SetTagsAsync(Guid profileId, IEnumerable<Guid> tagIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tagIds);
        var distinctTagIds = tagIds.Distinct().ToArray();

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureProfileExistsAsync(connection, transaction, profileId, cancellationToken).ConfigureAwait(false);

            await using var deleteCmd = connection.CreateCommand();
            deleteCmd.Transaction = transaction;
            deleteCmd.CommandText = "DELETE FROM ProfileTags WHERE ProfileId = $profileId;";
            deleteCmd.Parameters.AddWithValue("$profileId", SqliteValueHelper.ToGuidString(profileId));
            await deleteCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

            if (distinctTagIds.Length > 0)
            {
                await using var insertCmd = connection.CreateCommand();
                insertCmd.Transaction = transaction;
                insertCmd.CommandText = "INSERT INTO ProfileTags (ProfileId, TagId) VALUES ($profileId, $tagId);";
                var profileParam = insertCmd.Parameters.Add("$profileId", SqliteType.Text);
                profileParam.Value = SqliteValueHelper.ToGuidString(profileId);
                var tagParam = insertCmd.Parameters.Add("$tagId", SqliteType.Text);

                foreach (var tagId in distinctTagIds)
                {
                    tagParam.Value = SqliteValueHelper.ToGuidString(tagId);
                    await insertCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    public async Task AddTagAsync(Guid profileId, Guid tagId, CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "INSERT OR IGNORE INTO ProfileTags (ProfileId, TagId) VALUES ($profileId, $tagId);";
        cmd.Parameters.AddWithValue("$profileId", SqliteValueHelper.ToGuidString(profileId));
        cmd.Parameters.AddWithValue("$tagId", SqliteValueHelper.ToGuidString(tagId));
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> RemoveTagAsync(Guid profileId, Guid tagId, CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM ProfileTags WHERE ProfileId = $profileId AND TagId = $tagId;";
        cmd.Parameters.AddWithValue("$profileId", SqliteValueHelper.ToGuidString(profileId));
        cmd.Parameters.AddWithValue("$tagId", SqliteValueHelper.ToGuidString(tagId));
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    private static async Task EnsureProfileExistsAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid profileId,
        CancellationToken cancellationToken)
    {
        await using var existsCmd = connection.CreateCommand();
        existsCmd.Transaction = transaction;
        existsCmd.CommandText = "SELECT 1 FROM Profiles WHERE Id = $id LIMIT 1;";
        existsCmd.Parameters.AddWithValue("$id", SqliteValueHelper.ToGuidString(profileId));
        var exists = await existsCmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (exists is null)
        {
            throw new InvalidOperationException($"Profile '{profileId}' does not exist.");
        }
    }

    private static void BindCommon(SqliteCommand cmd, Profile profile)
    {
        cmd.Parameters.AddWithValue("$id", SqliteValueHelper.ToGuidString(profile.Id));
        cmd.Parameters.AddWithValue("$name", profile.Name);
        cmd.Parameters.AddWithValue("$groupId", SqliteValueHelper.ToNullableGuidParam(profile.GroupId));
        cmd.Parameters.AddWithValue("$proxyId", SqliteValueHelper.ToNullableGuidParam(profile.ProxyId));
        cmd.Parameters.AddWithValue("$browserCoreId", SqliteValueHelper.ToNullableGuidParam(profile.BrowserCoreId));
        cmd.Parameters.AddWithValue("$browserEngine", profile.BrowserEngine.ToString());
        cmd.Parameters.AddWithValue("$userDataDir", profile.UserDataDir);
        cmd.Parameters.AddWithValue("$fingerprintSeed", profile.FingerprintSeed ?? string.Empty);
        cmd.Parameters.AddWithValue("$fingerprintJson", string.IsNullOrEmpty(profile.FingerprintJson) ? "{}" : profile.FingerprintJson);
        cmd.Parameters.AddWithValue("$resourceLimitJson", string.IsNullOrEmpty(profile.ResourceLimitJson) ? "{}" : profile.ResourceLimitJson);
        cmd.Parameters.AddWithValue("$extensionIdsJson", string.IsNullOrEmpty(profile.ExtensionIdsJson) ? "[]" : profile.ExtensionIdsJson);
        cmd.Parameters.AddWithValue("$startupUrl", SqliteValueHelper.ToNullableParam(profile.StartupUrl));
        cmd.Parameters.AddWithValue("$startupUrlsJson", string.IsNullOrWhiteSpace(profile.StartupUrlsJson) ? "[]" : profile.StartupUrlsJson);
        cmd.Parameters.AddWithValue("$notes", SqliteValueHelper.ToNullableParam(profile.Notes));
        cmd.Parameters.AddWithValue("$status", profile.Status.ToString());
        cmd.Parameters.AddWithValue("$lastStartedAt", SqliteValueHelper.ToNullableIsoUtcParam(profile.LastStartedAt));
        cmd.Parameters.AddWithValue("$lastStoppedAt", SqliteValueHelper.ToNullableIsoUtcParam(profile.LastStoppedAt));
        cmd.Parameters.AddWithValue("$deletedAtUtc", SqliteValueHelper.ToNullableIsoUtcParam(profile.DeletedAtUtc));
        cmd.Parameters.AddWithValue("$updatedAt", SqliteValueHelper.ToIsoUtc(profile.UpdatedAt));
        cmd.Parameters.AddWithValue("$networkMode", (int)profile.NetworkMode);
        cmd.Parameters.AddWithValue("$vpnProfileId", SqliteValueHelper.ToNullableGuidParam(profile.VpnProfileId));
    }

    private static DateTimeOffset NormalizeUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => new DateTimeOffset(value, TimeSpan.Zero),
        DateTimeKind.Local => new DateTimeOffset(value.ToUniversalTime(), TimeSpan.Zero),
        _ => new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc), TimeSpan.Zero),
    };

    private static async Task<IReadOnlyList<Profile>> ReadListAsync(SqliteCommand cmd, CancellationToken cancellationToken)
    {
        var results = new List<Profile>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(Map(reader));
        }

        return results;
    }

    private static Profile Map(SqliteDataReader reader) => new()
    {
        Id = SqliteValueHelper.ParseGuid(reader.GetString(0)),
        Name = reader.GetString(1),
        GroupId = SqliteValueHelper.GetNullableGuid(reader, 2),
        ProxyId = SqliteValueHelper.GetNullableGuid(reader, 3),
        BrowserCoreId = SqliteValueHelper.GetNullableGuid(reader, 4),
        BrowserEngine = SqliteValueHelper.ParseEnum<BrowserEngineType>(reader.GetString(5), "BrowserEngine"),
        UserDataDir = reader.GetString(6),
        FingerprintSeed = reader.GetString(7),
        FingerprintJson = reader.GetString(8),
        ResourceLimitJson = reader.GetString(9),
        ExtensionIdsJson = reader.GetString(10),
        StartupUrl = SqliteValueHelper.GetNullableString(reader, 11),
        StartupUrlsJson = reader.GetString(12),
        Notes = SqliteValueHelper.GetNullableString(reader, 13),
        Status = SqliteValueHelper.ParseEnum<ProfileStatus>(reader.GetString(14), "Status"),
        LastStartedAt = SqliteValueHelper.GetNullableIsoUtc(reader, 15),
        LastStoppedAt = SqliteValueHelper.GetNullableIsoUtc(reader, 16),
        DeletedAtUtc = SqliteValueHelper.GetNullableIsoUtc(reader, 17),
        CreatedAt = SqliteValueHelper.ParseIsoUtc(reader.GetString(18)),
        UpdatedAt = SqliteValueHelper.ParseIsoUtc(reader.GetString(19)),
        NetworkMode = Enum.IsDefined((ProfileNetworkMode)reader.GetInt32(20))
            ? (ProfileNetworkMode)reader.GetInt32(20)
            : ProfileNetworkMode.Direct,
        VpnProfileId = SqliteValueHelper.GetNullableGuid(reader, 21),
    };
}
