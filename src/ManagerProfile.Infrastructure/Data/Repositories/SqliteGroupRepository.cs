using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Validation;
using Microsoft.Data.Sqlite;

namespace ManagerProfile.Infrastructure.Data.Repositories;

public sealed class SqliteGroupRepository : IGroupRepository
{
    private readonly SqliteConnectionFactory _connectionFactory;

    public SqliteGroupRepository(SqliteConnectionFactory connectionFactory)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        _connectionFactory = connectionFactory;
    }

    public async Task<ProfileGroup> CreateAsync(ProfileGroup group, CancellationToken cancellationToken = default)
    {
        EntityValidator.ValidateGroup(group);
        if (group.Id == Guid.Empty)
        {
            group.Id = Guid.NewGuid();
        }

        var now = DateTimeOffset.UtcNow;
        group.CreatedAt = now;
        group.UpdatedAt = now;

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO Groups (Id, Name, Description, Color, SortOrder, CreatedAt, UpdatedAt)
            VALUES ($id, $name, $description, $color, $sortOrder, $createdAt, $updatedAt);
            """;
        cmd.Parameters.AddWithValue("$id", SqliteValueHelper.ToGuidString(group.Id));
        cmd.Parameters.AddWithValue("$name", group.Name);
        cmd.Parameters.AddWithValue("$description", SqliteValueHelper.ToNullableParam(group.Description));
        cmd.Parameters.AddWithValue("$color", SqliteValueHelper.ToNullableParam(group.Color));
        cmd.Parameters.AddWithValue("$sortOrder", group.SortOrder);
        cmd.Parameters.AddWithValue("$createdAt", SqliteValueHelper.ToIsoUtc(group.CreatedAt));
        cmd.Parameters.AddWithValue("$updatedAt", SqliteValueHelper.ToIsoUtc(group.UpdatedAt));
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return group;
    }

    public async Task<ProfileGroup?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT Id, Name, Description, Color, SortOrder, CreatedAt, UpdatedAt FROM Groups WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$id", SqliteValueHelper.ToGuidString(id));

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Map(reader) : null;
    }

    public async Task<ProfileGroup?> GetByNameAsync(string name, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT Id, Name, Description, Color, SortOrder, CreatedAt, UpdatedAt FROM Groups WHERE Name = $name COLLATE NOCASE;";
        cmd.Parameters.AddWithValue("$name", name);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Map(reader) : null;
    }

    public async Task<IReadOnlyList<ProfileGroup>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT Id, Name, Description, Color, SortOrder, CreatedAt, UpdatedAt FROM Groups ORDER BY SortOrder, Name COLLATE NOCASE;";

        var results = new List<ProfileGroup>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(Map(reader));
        }

        return results;
    }

    public async Task<bool> UpdateAsync(ProfileGroup group, CancellationToken cancellationToken = default)
    {
        EntityValidator.ValidateGroup(group);
        group.UpdatedAt = DateTimeOffset.UtcNow;

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            UPDATE Groups
            SET Name = $name,
                Description = $description,
                Color = $color,
                SortOrder = $sortOrder,
                UpdatedAt = $updatedAt
            WHERE Id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", SqliteValueHelper.ToGuidString(group.Id));
        cmd.Parameters.AddWithValue("$name", group.Name);
        cmd.Parameters.AddWithValue("$description", SqliteValueHelper.ToNullableParam(group.Description));
        cmd.Parameters.AddWithValue("$color", SqliteValueHelper.ToNullableParam(group.Color));
        cmd.Parameters.AddWithValue("$sortOrder", group.SortOrder);
        cmd.Parameters.AddWithValue("$updatedAt", SqliteValueHelper.ToIsoUtc(group.UpdatedAt));
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM Groups WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$id", SqliteValueHelper.ToGuidString(id));
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    private static ProfileGroup Map(SqliteDataReader reader) => new()
    {
        Id = SqliteValueHelper.ParseGuid(reader.GetString(0)),
        Name = reader.GetString(1),
        Description = SqliteValueHelper.GetNullableString(reader, 2),
        Color = SqliteValueHelper.GetNullableString(reader, 3),
        SortOrder = reader.GetInt32(4),
        CreatedAt = SqliteValueHelper.ParseIsoUtc(reader.GetString(5)),
        UpdatedAt = SqliteValueHelper.ParseIsoUtc(reader.GetString(6)),
    };
}
