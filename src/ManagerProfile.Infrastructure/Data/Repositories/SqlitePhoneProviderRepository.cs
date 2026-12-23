using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Validation;
using Microsoft.Data.Sqlite;

namespace ManagerProfile.Infrastructure.Data.Repositories;

public sealed class SqlitePhoneProviderRepository : IPhoneProviderRepository
{
    private const string SelectColumns = """
        Id, Name, ProviderType, SupportedOs, BaseUrl, CredentialsJson,
        IsBuiltIn, IsEnabled, CreatedAtUtc, UpdatedAtUtc
        """;

    private readonly SqliteConnectionFactory _connectionFactory;

    public SqlitePhoneProviderRepository(SqliteConnectionFactory connectionFactory)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        _connectionFactory = connectionFactory;
    }

    public async Task<PhoneProviderConfig> CreateAsync(PhoneProviderConfig provider, CancellationToken cancellationToken = default)
    {
        EntityValidator.ValidatePhoneProvider(provider);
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
            INSERT INTO PhoneProviders (
                Id, Name, ProviderType, SupportedOs, BaseUrl, CredentialsJson,
                IsBuiltIn, IsEnabled, CreatedAtUtc, UpdatedAtUtc
            ) VALUES (
                $id, $name, $providerType, $supportedOs, $baseUrl, $credentialsJson,
                $isBuiltIn, $isEnabled, $createdAtUtc, $updatedAtUtc
            );
            """;
        BindCommon(cmd, provider);
        cmd.Parameters.AddWithValue("$createdAtUtc", SqliteValueHelper.ToIsoUtc(provider.CreatedAtUtc));
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return provider;
    }

    public async Task<PhoneProviderConfig?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {SelectColumns} FROM PhoneProviders WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$id", SqliteValueHelper.ToGuidString(id));

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Map(reader) : null;
    }

    public async Task<PhoneProviderConfig?> GetByTypeAsync(PhoneProviderType providerType, CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"""
            SELECT {SelectColumns}
            FROM PhoneProviders
            WHERE ProviderType = $providerType
            ORDER BY IsBuiltIn DESC, CreatedAtUtc ASC
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$providerType", providerType.ToString());

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Map(reader) : null;
    }

    public async Task<IReadOnlyList<PhoneProviderConfig>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {SelectColumns} FROM PhoneProviders ORDER BY IsEnabled DESC, IsBuiltIn DESC, Name COLLATE NOCASE;";

        var results = new List<PhoneProviderConfig>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(Map(reader));
        }

        return results;
    }

    public async Task<bool> UpdateAsync(PhoneProviderConfig provider, CancellationToken cancellationToken = default)
    {
        EntityValidator.ValidatePhoneProvider(provider);
        provider.UpdatedAtUtc = DateTimeOffset.UtcNow;

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            UPDATE PhoneProviders
            SET Name = $name,
                ProviderType = $providerType,
                SupportedOs = $supportedOs,
                BaseUrl = $baseUrl,
                CredentialsJson = $credentialsJson,
                IsBuiltIn = $isBuiltIn,
                IsEnabled = $isEnabled,
                UpdatedAtUtc = $updatedAtUtc
            WHERE Id = $id;
            """;
        BindCommon(cmd, provider);
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var checkCmd = connection.CreateCommand();
        checkCmd.CommandText = "SELECT IsBuiltIn FROM PhoneProviders WHERE Id = $id;";
        checkCmd.Parameters.AddWithValue("$id", SqliteValueHelper.ToGuidString(id));
        var scalar = await checkCmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (scalar is null)
        {
            return false;
        }

        if (Convert.ToInt32(scalar) != 0)
        {
            throw new InvalidOperationException("Cannot delete a built-in phone provider.");
        }

        await using var deleteCmd = connection.CreateCommand();
        deleteCmd.CommandText = "DELETE FROM PhoneProviders WHERE Id = $id;";
        deleteCmd.Parameters.AddWithValue("$id", SqliteValueHelper.ToGuidString(id));
        return await deleteCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    private static void BindCommon(SqliteCommand cmd, PhoneProviderConfig provider)
    {
        cmd.Parameters.AddWithValue("$id", SqliteValueHelper.ToGuidString(provider.Id));
        cmd.Parameters.AddWithValue("$name", provider.Name.Trim());
        cmd.Parameters.AddWithValue("$providerType", provider.ProviderType.ToString());
        cmd.Parameters.AddWithValue("$supportedOs", provider.SupportedOs.ToString());
        cmd.Parameters.AddWithValue("$baseUrl", SqliteValueHelper.ToNullableParam(provider.BaseUrl));
        cmd.Parameters.AddWithValue("$credentialsJson", string.IsNullOrWhiteSpace(provider.CredentialsJson) ? "{}" : provider.CredentialsJson);
        cmd.Parameters.AddWithValue("$isBuiltIn", provider.IsBuiltIn ? 1 : 0);
        cmd.Parameters.AddWithValue("$isEnabled", provider.IsEnabled ? 1 : 0);
        cmd.Parameters.AddWithValue("$updatedAtUtc", SqliteValueHelper.ToIsoUtc(provider.UpdatedAtUtc));
    }

    private static PhoneProviderConfig Map(SqliteDataReader reader) => new()
    {
        Id = SqliteValueHelper.ParseGuid(reader.GetString(0)),
        Name = reader.GetString(1),
        ProviderType = SqliteValueHelper.ParseEnum<PhoneProviderType>(reader.GetString(2), "ProviderType"),
        SupportedOs = SqliteValueHelper.ParseEnum<PhoneOsSupport>(reader.GetString(3), "SupportedOs"),
        BaseUrl = SqliteValueHelper.GetNullableString(reader, 4),
        CredentialsJson = reader.GetString(5),
        IsBuiltIn = reader.GetInt32(6) != 0,
        IsEnabled = reader.GetInt32(7) != 0,
        CreatedAtUtc = SqliteValueHelper.ParseIsoUtc(reader.GetString(8)),
        UpdatedAtUtc = SqliteValueHelper.ParseIsoUtc(reader.GetString(9)),
    };
}
