using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Validation;
using Microsoft.Data.Sqlite;

namespace ManagerProfile.Infrastructure.Data.Repositories;

public sealed class SqliteExtensionRepository : IExtensionRepository
{
    private const string SelectColumns = """
        Id, Name, Version, Path, Description, IsEnabledByDefault, CreatedAt, UpdatedAt
        """;

    private readonly SqliteConnectionFactory _connectionFactory;

    public SqliteExtensionRepository(SqliteConnectionFactory connectionFactory)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        _connectionFactory = connectionFactory;
    }

    public async Task<BrowserExtension> CreateAsync(BrowserExtension extension, CancellationToken cancellationToken = default)
    {
        EntityValidator.ValidateExtension(extension);
        if (extension.Id == Guid.Empty)
        {
            extension.Id = Guid.NewGuid();
        }

        var now = DateTimeOffset.UtcNow;
        extension.CreatedAt = now;
        extension.UpdatedAt = now;

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO Extensions (Id, Name, Version, Path, Description, IsEnabledByDefault, CreatedAt, UpdatedAt)
            VALUES ($id, $name, $version, $path, $description, $isEnabledByDefault, $createdAt, $updatedAt);
            """;
        BindCommon(cmd, extension);
        cmd.Parameters.AddWithValue("$createdAt", SqliteValueHelper.ToIsoUtc(extension.CreatedAt));
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return extension;
    }

    public async Task<BrowserExtension?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {SelectColumns} FROM Extensions WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$id", SqliteValueHelper.ToGuidString(id));

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Map(reader) : null;
    }

    public async Task<IReadOnlyList<BrowserExtension>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {SelectColumns} FROM Extensions ORDER BY Name COLLATE NOCASE;";

        var results = new List<BrowserExtension>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(Map(reader));
        }

        return results;
    }

    public async Task<bool> UpdateAsync(BrowserExtension extension, CancellationToken cancellationToken = default)
    {
        EntityValidator.ValidateExtension(extension);
        extension.UpdatedAt = DateTimeOffset.UtcNow;

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            UPDATE Extensions
            SET Name = $name,
                Version = $version,
                Path = $path,
                Description = $description,
                IsEnabledByDefault = $isEnabledByDefault,
                UpdatedAt = $updatedAt
            WHERE Id = $id;
            """;
        BindCommon(cmd, extension);
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM Extensions WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$id", SqliteValueHelper.ToGuidString(id));
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    private static void BindCommon(SqliteCommand cmd, BrowserExtension extension)
    {
        cmd.Parameters.AddWithValue("$id", SqliteValueHelper.ToGuidString(extension.Id));
        cmd.Parameters.AddWithValue("$name", extension.Name);
        cmd.Parameters.AddWithValue("$version", SqliteValueHelper.ToNullableParam(extension.Version));
        cmd.Parameters.AddWithValue("$path", extension.Path);
        cmd.Parameters.AddWithValue("$description", SqliteValueHelper.ToNullableParam(extension.Description));
        cmd.Parameters.AddWithValue("$isEnabledByDefault", extension.IsEnabledByDefault ? 1 : 0);
        cmd.Parameters.AddWithValue("$updatedAt", SqliteValueHelper.ToIsoUtc(extension.UpdatedAt));
    }

    private static BrowserExtension Map(SqliteDataReader reader) => new()
    {
        Id = SqliteValueHelper.ParseGuid(reader.GetString(0)),
        Name = reader.GetString(1),
        Version = SqliteValueHelper.GetNullableString(reader, 2),
        Path = reader.GetString(3),
        Description = SqliteValueHelper.GetNullableString(reader, 4),
        IsEnabledByDefault = reader.GetInt32(5) == 1,
        CreatedAt = SqliteValueHelper.ParseIsoUtc(reader.GetString(6)),
        UpdatedAt = SqliteValueHelper.ParseIsoUtc(reader.GetString(7)),
    };
}
