using ManagerProfile.Core.Interfaces;
using Microsoft.Data.Sqlite;

namespace ManagerProfile.Infrastructure.Data.Migrations;

public sealed class DatabaseMigrator : IDatabaseInitializer
{
    private readonly SqliteConnectionFactory _connectionFactory;
    private readonly IReadOnlyList<IDatabaseMigration> _migrations;

    public DatabaseMigrator(
        SqliteConnectionFactory connectionFactory,
        IEnumerable<IDatabaseMigration>? migrations = null)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        _connectionFactory = connectionFactory;
        _migrations = (migrations ?? DefaultMigrations())
            .OrderBy(m => m.Version)
            .ToArray();

        EnsureUniqueVersions(_migrations);
    }

    public static IReadOnlyList<IDatabaseMigration> DefaultMigrations() =>
    [
        new V001InitialSchema(),
        new V002AddResourceLimits(),
        new V003AddAutomationScheduler(),
        new V004AddStartupUrls(),
        new V005AddCloudPhones(),
        new V006AddRedroidProvider(),
        new V007AddPhoneRamModeAndBootstrapApps(),
        new V008AddProxyRotateUrl(),
        new V009AddProfileSoftDelete(),
        new V010AddVpnProfilesAndNetworkMode(),
        new V011AddVpnProviders(),
        new V012AddPhoneVpnNetworkMode(),
    ];

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        if (!_connectionFactory.Options.IsInMemory)
        {
            await using var walCommand = connection.CreateCommand();
            walCommand.CommandText = "PRAGMA journal_mode = WAL;";
            await walCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await EnsureMigrationTableAsync(connection, cancellationToken).ConfigureAwait(false);
        var appliedVersions = await GetAppliedVersionsAsync(connection, cancellationToken).ConfigureAwait(false);

        foreach (var migration in _migrations)
        {
            if (appliedVersions.Contains(migration.Version))
            {
                continue;
            }

            await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await migration.ApplyAsync(connection, transaction, cancellationToken).ConfigureAwait(false);

                await using var recordCommand = connection.CreateCommand();
                recordCommand.Transaction = transaction;
                recordCommand.CommandText = """
                    INSERT INTO SchemaMigrations (Version, Name, AppliedAt)
                    VALUES ($version, $name, $appliedAt);
                    """;
                recordCommand.Parameters.AddWithValue("$version", migration.Version);
                recordCommand.Parameters.AddWithValue("$name", migration.Name);
                recordCommand.Parameters.AddWithValue("$appliedAt", SqliteValueHelper.ToIsoUtc(DateTimeOffset.UtcNow));
                await recordCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                throw;
            }
        }
    }

    public async Task<int> GetCurrentSchemaVersionAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await EnsureMigrationTableAsync(connection, cancellationToken).ConfigureAwait(false);

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COALESCE(MAX(Version), 0) FROM SchemaMigrations;";
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(result);
    }

    private static async Task EnsureMigrationTableAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS SchemaMigrations (
                Version INTEGER PRIMARY KEY NOT NULL,
                Name TEXT NOT NULL,
                AppliedAt TEXT NOT NULL
            );
            """;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<HashSet<int>> GetAppliedVersionsAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        var versions = new HashSet<int>();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Version FROM SchemaMigrations ORDER BY Version;";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            versions.Add(reader.GetInt32(0));
        }

        return versions;
    }

    private static void EnsureUniqueVersions(IReadOnlyList<IDatabaseMigration> migrations)
    {
        var seen = new HashSet<int>();
        foreach (var migration in migrations)
        {
            if (migration.Version <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(migrations), migration.Version, "Migration version must be positive.");
            }

            if (!seen.Add(migration.Version))
            {
                throw new InvalidOperationException($"Duplicate migration version detected: {migration.Version}.");
            }
        }
    }
}
