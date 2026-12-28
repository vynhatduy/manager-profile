using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Security;
using ManagerProfile.Core.Validation;
using Microsoft.Data.Sqlite;

namespace ManagerProfile.Infrastructure.Data.Repositories;

public sealed class SqliteAppSettingsRepository : IAppSettingsRepository
{
    public static readonly IReadOnlySet<string> SensitiveKeys = new HashSet<string>(StringComparer.Ordinal)
    {
        CloudSyncSettings.S3SecretAccessKeyKey,
        CloudSyncSettings.SftpPasswordKey,
        CloudSyncSettings.SftpPrivateKeyPassphraseKey,
        CloudSyncSettings.EncryptionPassphraseKey,
        "api.key",
    };

    private readonly SqliteConnectionFactory _connectionFactory;
    private readonly ISecretProtector? _secretProtector;

    public SqliteAppSettingsRepository(
        SqliteConnectionFactory connectionFactory,
        ISecretProtector? secretProtector = null)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        _connectionFactory = connectionFactory;
        _secretProtector = secretProtector;
    }

    public async Task<string?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        EntityValidator.ValidateSettingKey(key);

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT Value FROM AppSettings WHERE Key = $key;";
        cmd.Parameters.AddWithValue("$key", key);
        var result = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return result is string str ? UnprotectIfSensitive(key, str) : null;
    }

    public async Task SetAsync(string key, string value, CancellationToken cancellationToken = default)
    {
        EntityValidator.ValidateSettingKey(key);
        ArgumentNullException.ThrowIfNull(value);

        var storedValue = ProtectIfSensitive(key, value);

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO AppSettings (Key, Value, UpdatedAt)
            VALUES ($key, $value, $updatedAt)
            ON CONFLICT(Key) DO UPDATE SET
                Value = excluded.Value,
                UpdatedAt = excluded.UpdatedAt;
            """;
        cmd.Parameters.AddWithValue("$key", key);
        cmd.Parameters.AddWithValue("$value", storedValue);
        cmd.Parameters.AddWithValue("$updatedAt", SqliteValueHelper.ToIsoUtc(DateTimeOffset.UtcNow));
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AppSetting>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT Key, Value, UpdatedAt FROM AppSettings ORDER BY Key;";

        var results = new List<AppSetting>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var key = reader.GetString(0);
            results.Add(new AppSetting
            {
                Key = key,
                Value = UnprotectIfSensitive(key, reader.GetString(1)),
                UpdatedAt = SqliteValueHelper.ParseIsoUtc(reader.GetString(2)),
            });
        }

        return results;
    }

    public async Task<bool> DeleteAsync(string key, CancellationToken cancellationToken = default)
    {
        EntityValidator.ValidateSettingKey(key);

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM AppSettings WHERE Key = $key;";
        cmd.Parameters.AddWithValue("$key", key);
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    private string ProtectIfSensitive(string key, string value)
    {
        if (_secretProtector is null || string.IsNullOrEmpty(value) || !SensitiveKeys.Contains(key))
        {
            return value;
        }

        return _secretProtector.Protect(value);
    }

    private string UnprotectIfSensitive(string key, string value)
    {
        if (_secretProtector is null || string.IsNullOrEmpty(value) || !SensitiveKeys.Contains(key))
        {
            return value;
        }

        return _secretProtector.Unprotect(value);
    }
}
