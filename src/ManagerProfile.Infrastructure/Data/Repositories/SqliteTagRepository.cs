using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Validation;
using Microsoft.Data.Sqlite;

namespace ManagerProfile.Infrastructure.Data.Repositories;

public sealed class SqliteTagRepository : ITagRepository
{
    private readonly SqliteConnectionFactory _connectionFactory;

    public SqliteTagRepository(SqliteConnectionFactory connectionFactory)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        _connectionFactory = connectionFactory;
    }

    public async Task<Tag> CreateAsync(Tag tag, CancellationToken cancellationToken = default)
    {
        EntityValidator.ValidateTag(tag);
        if (tag.Id == Guid.Empty)
        {
            tag.Id = Guid.NewGuid();
        }

        tag.CreatedAt = DateTimeOffset.UtcNow;

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO Tags (Id, Name, Color, CreatedAt)
            VALUES ($id, $name, $color, $createdAt);
            """;
        cmd.Parameters.AddWithValue("$id", SqliteValueHelper.ToGuidString(tag.Id));
        cmd.Parameters.AddWithValue("$name", tag.Name);
        cmd.Parameters.AddWithValue("$color", SqliteValueHelper.ToNullableParam(tag.Color));
        cmd.Parameters.AddWithValue("$createdAt", SqliteValueHelper.ToIsoUtc(tag.CreatedAt));
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return tag;
    }

    public async Task<Tag?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT Id, Name, Color, CreatedAt FROM Tags WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$id", SqliteValueHelper.ToGuidString(id));

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Map(reader) : null;
    }

    public async Task<Tag?> GetByNameAsync(string name, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT Id, Name, Color, CreatedAt FROM Tags WHERE Name = $name COLLATE NOCASE;";
        cmd.Parameters.AddWithValue("$name", name);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Map(reader) : null;
    }

    public async Task<IReadOnlyList<Tag>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT Id, Name, Color, CreatedAt FROM Tags ORDER BY Name COLLATE NOCASE;";

        var results = new List<Tag>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(Map(reader));
        }

        return results;
    }

    public async Task<bool> UpdateAsync(Tag tag, CancellationToken cancellationToken = default)
    {
        EntityValidator.ValidateTag(tag);

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            UPDATE Tags
            SET Name = $name,
                Color = $color
            WHERE Id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", SqliteValueHelper.ToGuidString(tag.Id));
        cmd.Parameters.AddWithValue("$name", tag.Name);
        cmd.Parameters.AddWithValue("$color", SqliteValueHelper.ToNullableParam(tag.Color));
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM Tags WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$id", SqliteValueHelper.ToGuidString(id));
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    private static Tag Map(SqliteDataReader reader) => new()
    {
        Id = SqliteValueHelper.ParseGuid(reader.GetString(0)),
        Name = reader.GetString(1),
        Color = SqliteValueHelper.GetNullableString(reader, 2),
        CreatedAt = SqliteValueHelper.ParseIsoUtc(reader.GetString(3)),
    };
}
