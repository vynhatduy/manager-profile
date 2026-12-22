using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Validation;
using Microsoft.Data.Sqlite;

namespace ManagerProfile.Infrastructure.Data.Repositories;

public sealed class SqliteProxyRepository : IProxyRepository
{
    private const string SelectColumns = """
        Id, Name, ProxyType, Host, Port, Username, Password,
        CountryCode, Timezone, Locale, LastIp, LatencyMs,
        Status, LastCheckedAt, CreatedAt, UpdatedAt
        """;

    private readonly SqliteConnectionFactory _connectionFactory;

    public SqliteProxyRepository(SqliteConnectionFactory connectionFactory)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        _connectionFactory = connectionFactory;
    }

    public async Task<ProxyServer> CreateAsync(ProxyServer proxy, CancellationToken cancellationToken = default)
    {
        EntityValidator.ValidateProxy(proxy);
        if (proxy.Id == Guid.Empty)
        {
            proxy.Id = Guid.NewGuid();
        }

        var now = DateTimeOffset.UtcNow;
        proxy.CreatedAt = now;
        proxy.UpdatedAt = now;

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO Proxies (
                Id, Name, ProxyType, Host, Port, Username, Password,
                CountryCode, Timezone, Locale, LastIp, LatencyMs,
                Status, LastCheckedAt, CreatedAt, UpdatedAt
            ) VALUES (
                $id, $name, $proxyType, $host, $port, $username, $password,
                $countryCode, $timezone, $locale, $lastIp, $latencyMs,
                $status, $lastCheckedAt, $createdAt, $updatedAt
            );
            """;
        BindCommon(cmd, proxy);
        cmd.Parameters.AddWithValue("$createdAt", SqliteValueHelper.ToIsoUtc(proxy.CreatedAt));
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return proxy;
    }

    public async Task<ProxyServer?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {SelectColumns} FROM Proxies WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$id", SqliteValueHelper.ToGuidString(id));

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Map(reader) : null;
    }

    public async Task<IReadOnlyList<ProxyServer>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {SelectColumns} FROM Proxies ORDER BY CreatedAt DESC;";
        return await ReadListAsync(cmd, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ProxyServer>> GetByStatusAsync(ProxyStatus status, CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {SelectColumns} FROM Proxies WHERE Status = $status ORDER BY CreatedAt DESC;";
        cmd.Parameters.AddWithValue("$status", status.ToString());
        return await ReadListAsync(cmd, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> UpdateAsync(ProxyServer proxy, CancellationToken cancellationToken = default)
    {
        EntityValidator.ValidateProxy(proxy);
        proxy.UpdatedAt = DateTimeOffset.UtcNow;

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            UPDATE Proxies
            SET Name = $name,
                ProxyType = $proxyType,
                Host = $host,
                Port = $port,
                Username = $username,
                Password = $password,
                CountryCode = $countryCode,
                Timezone = $timezone,
                Locale = $locale,
                LastIp = $lastIp,
                LatencyMs = $latencyMs,
                Status = $status,
                LastCheckedAt = $lastCheckedAt,
                UpdatedAt = $updatedAt
            WHERE Id = $id;
            """;
        BindCommon(cmd, proxy);
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM Proxies WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$id", SqliteValueHelper.ToGuidString(id));
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    private static void BindCommon(SqliteCommand cmd, ProxyServer proxy)
    {
        cmd.Parameters.AddWithValue("$id", SqliteValueHelper.ToGuidString(proxy.Id));
        cmd.Parameters.AddWithValue("$name", SqliteValueHelper.ToNullableParam(proxy.Name));
        cmd.Parameters.AddWithValue("$proxyType", proxy.ProxyType.ToString());
        cmd.Parameters.AddWithValue("$host", proxy.Host);
        cmd.Parameters.AddWithValue("$port", proxy.Port);
        cmd.Parameters.AddWithValue("$username", SqliteValueHelper.ToNullableParam(proxy.Username));
        cmd.Parameters.AddWithValue("$password", SqliteValueHelper.ToNullableParam(proxy.Password));
        cmd.Parameters.AddWithValue("$countryCode", SqliteValueHelper.ToNullableParam(proxy.CountryCode));
        cmd.Parameters.AddWithValue("$timezone", SqliteValueHelper.ToNullableParam(proxy.Timezone));
        cmd.Parameters.AddWithValue("$locale", SqliteValueHelper.ToNullableParam(proxy.Locale));
        cmd.Parameters.AddWithValue("$lastIp", SqliteValueHelper.ToNullableParam(proxy.LastIp));
        cmd.Parameters.AddWithValue("$latencyMs", SqliteValueHelper.ToNullableIntParam(proxy.LatencyMs));
        cmd.Parameters.AddWithValue("$status", proxy.Status.ToString());
        cmd.Parameters.AddWithValue("$lastCheckedAt", SqliteValueHelper.ToNullableIsoUtcParam(proxy.LastCheckedAt));
        cmd.Parameters.AddWithValue("$updatedAt", SqliteValueHelper.ToIsoUtc(proxy.UpdatedAt));
    }

    private static async Task<IReadOnlyList<ProxyServer>> ReadListAsync(SqliteCommand cmd, CancellationToken cancellationToken)
    {
        var results = new List<ProxyServer>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(Map(reader));
        }

        return results;
    }

    private static ProxyServer Map(SqliteDataReader reader) => new()
    {
        Id = SqliteValueHelper.ParseGuid(reader.GetString(0)),
        Name = SqliteValueHelper.GetNullableString(reader, 1),
        ProxyType = SqliteValueHelper.ParseEnum<ProxyType>(reader.GetString(2), "ProxyType"),
        Host = reader.GetString(3),
        Port = reader.GetInt32(4),
        Username = SqliteValueHelper.GetNullableString(reader, 5),
        Password = SqliteValueHelper.GetNullableString(reader, 6),
        CountryCode = SqliteValueHelper.GetNullableString(reader, 7),
        Timezone = SqliteValueHelper.GetNullableString(reader, 8),
        Locale = SqliteValueHelper.GetNullableString(reader, 9),
        LastIp = SqliteValueHelper.GetNullableString(reader, 10),
        LatencyMs = SqliteValueHelper.GetNullableInt(reader, 11),
        Status = SqliteValueHelper.ParseEnum<ProxyStatus>(reader.GetString(12), "Status"),
        LastCheckedAt = SqliteValueHelper.GetNullableIsoUtc(reader, 13),
        CreatedAt = SqliteValueHelper.ParseIsoUtc(reader.GetString(14)),
        UpdatedAt = SqliteValueHelper.ParseIsoUtc(reader.GetString(15)),
    };
}
