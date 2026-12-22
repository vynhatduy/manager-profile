using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Validation;
using Microsoft.Data.Sqlite;

namespace ManagerProfile.Infrastructure.Data.Repositories;

public sealed class SqliteBrowserCoreRepository : IBrowserCoreRepository
{
    private const string SelectColumns = """
        Id, Name, EngineType, Version, ExecutablePath, InstallDirectory,
        ChecksumSha256, IsSystemBrowser, IsDefault, IsInstalled, InstalledAt, UpdatedAt
        """;

    private readonly SqliteConnectionFactory _connectionFactory;

    public SqliteBrowserCoreRepository(SqliteConnectionFactory connectionFactory)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        _connectionFactory = connectionFactory;
    }

    public async Task<BrowserCore> CreateAsync(BrowserCore core, CancellationToken cancellationToken = default)
    {
        EntityValidator.ValidateBrowserCore(core);
        if (core.Id == Guid.Empty)
        {
            core.Id = Guid.NewGuid();
        }

        var now = DateTimeOffset.UtcNow;
        core.InstalledAt = now;
        core.UpdatedAt = now;

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (core.IsDefault)
            {
                await ClearDefaultForEngineAsync(connection, transaction, core.EngineType, core.Id, cancellationToken).ConfigureAwait(false);
            }

            await using var cmd = connection.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = """
                INSERT INTO BrowserCores (
                    Id, Name, EngineType, Version, ExecutablePath, InstallDirectory,
                    ChecksumSha256, IsSystemBrowser, IsDefault, IsInstalled, InstalledAt, UpdatedAt
                ) VALUES (
                    $id, $name, $engineType, $version, $executablePath, $installDirectory,
                    $checksumSha256, $isSystemBrowser, $isDefault, $isInstalled, $installedAt, $updatedAt
                );
                """;
            BindCommon(cmd, core);
            cmd.Parameters.AddWithValue("$installedAt", SqliteValueHelper.ToIsoUtc(core.InstalledAt));
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return core;
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<BrowserCore?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {SelectColumns} FROM BrowserCores WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$id", SqliteValueHelper.ToGuidString(id));

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Map(reader) : null;
    }

    public async Task<IReadOnlyList<BrowserCore>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {SelectColumns} FROM BrowserCores ORDER BY EngineType, IsDefault DESC, Version DESC;";
        return await ReadListAsync(cmd, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<BrowserCore>> GetByEngineAsync(BrowserEngineType engineType, CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {SelectColumns} FROM BrowserCores WHERE EngineType = $engineType ORDER BY IsDefault DESC, Version DESC;";
        cmd.Parameters.AddWithValue("$engineType", engineType.ToString());
        return await ReadListAsync(cmd, cancellationToken).ConfigureAwait(false);
    }

    public async Task<BrowserCore?> GetDefaultAsync(BrowserEngineType engineType, CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {SelectColumns} FROM BrowserCores WHERE EngineType = $engineType AND IsDefault = 1 LIMIT 1;";
        cmd.Parameters.AddWithValue("$engineType", engineType.ToString());

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Map(reader) : null;
    }

    public async Task<bool> UpdateAsync(BrowserCore core, CancellationToken cancellationToken = default)
    {
        EntityValidator.ValidateBrowserCore(core);
        core.UpdatedAt = DateTimeOffset.UtcNow;

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (core.IsDefault)
            {
                await ClearDefaultForEngineAsync(connection, transaction, core.EngineType, core.Id, cancellationToken).ConfigureAwait(false);
            }

            await using var cmd = connection.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = """
                UPDATE BrowserCores
                SET Name = $name,
                    EngineType = $engineType,
                    Version = $version,
                    ExecutablePath = $executablePath,
                    InstallDirectory = $installDirectory,
                    ChecksumSha256 = $checksumSha256,
                    IsSystemBrowser = $isSystemBrowser,
                    IsDefault = $isDefault,
                    IsInstalled = $isInstalled,
                    UpdatedAt = $updatedAt
                WHERE Id = $id;
                """;
            BindCommon(cmd, core);
            var affected = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            if (affected == 0)
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return false;
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM BrowserCores WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$id", SqliteValueHelper.ToGuidString(id));
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    private static async Task ClearDefaultForEngineAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        BrowserEngineType engineType,
        Guid excludedId,
        CancellationToken cancellationToken)
    {
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            UPDATE BrowserCores
            SET IsDefault = 0
            WHERE EngineType = $engineType AND Id <> $excludedId AND IsDefault = 1;
            """;
        cmd.Parameters.AddWithValue("$engineType", engineType.ToString());
        cmd.Parameters.AddWithValue("$excludedId", SqliteValueHelper.ToGuidString(excludedId));
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static void BindCommon(SqliteCommand cmd, BrowserCore core)
    {
        cmd.Parameters.AddWithValue("$id", SqliteValueHelper.ToGuidString(core.Id));
        cmd.Parameters.AddWithValue("$name", core.Name);
        cmd.Parameters.AddWithValue("$engineType", core.EngineType.ToString());
        cmd.Parameters.AddWithValue("$version", core.Version);
        cmd.Parameters.AddWithValue("$executablePath", core.ExecutablePath);
        cmd.Parameters.AddWithValue("$installDirectory", SqliteValueHelper.ToNullableParam(core.InstallDirectory));
        cmd.Parameters.AddWithValue("$checksumSha256", SqliteValueHelper.ToNullableParam(core.ChecksumSha256));
        cmd.Parameters.AddWithValue("$isSystemBrowser", core.IsSystemBrowser ? 1 : 0);
        cmd.Parameters.AddWithValue("$isDefault", core.IsDefault ? 1 : 0);
        cmd.Parameters.AddWithValue("$isInstalled", core.IsInstalled ? 1 : 0);
        cmd.Parameters.AddWithValue("$updatedAt", SqliteValueHelper.ToIsoUtc(core.UpdatedAt));
    }

    private static async Task<IReadOnlyList<BrowserCore>> ReadListAsync(SqliteCommand cmd, CancellationToken cancellationToken)
    {
        var results = new List<BrowserCore>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(Map(reader));
        }

        return results;
    }

    private static BrowserCore Map(SqliteDataReader reader) => new()
    {
        Id = SqliteValueHelper.ParseGuid(reader.GetString(0)),
        Name = reader.GetString(1),
        EngineType = SqliteValueHelper.ParseEnum<BrowserEngineType>(reader.GetString(2), "EngineType"),
        Version = reader.GetString(3),
        ExecutablePath = reader.GetString(4),
        InstallDirectory = SqliteValueHelper.GetNullableString(reader, 5),
        ChecksumSha256 = SqliteValueHelper.GetNullableString(reader, 6),
        IsSystemBrowser = reader.GetInt32(7) == 1,
        IsDefault = reader.GetInt32(8) == 1,
        IsInstalled = reader.GetInt32(9) == 1,
        InstalledAt = SqliteValueHelper.ParseIsoUtc(reader.GetString(10)),
        UpdatedAt = SqliteValueHelper.ParseIsoUtc(reader.GetString(11)),
    };
}
