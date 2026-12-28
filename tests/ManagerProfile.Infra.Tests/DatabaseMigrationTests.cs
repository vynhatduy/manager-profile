using ManagerProfile.Infrastructure.Data;
using ManagerProfile.Infrastructure.Data.Migrations;
using Microsoft.Data.Sqlite;

namespace ManagerProfile.Infra.Tests;

public sealed class DatabaseMigrationTests : IAsyncLifetime
{
    private readonly SqliteTestDatabase _db = new();

    public Task InitializeAsync() => _db.InitializeAsync();
    public Task DisposeAsync() => _db.DisposeAsync();

    [Fact]
    public async Task InitializeAsync_CreatesAllEightRequiredTablesAndMigrationTable()
    {
        var expectedTables = new[]
        {
            "AppSettings",
            "BrowserCores",
            "Extensions",
            "Groups",
            "JobExecutionLogs",
            "PhoneProfiles",
            "PhoneProfileTags",
            "PhoneProviders",
            "Profiles",
            "ProfileTags",
            "Proxies",
            "ScheduledJobs",
            "SchemaMigrations",
            "Tags",
            "VpnProfiles",
            "VpnProviders",
        }.OrderBy(name => name, StringComparer.Ordinal).ToArray();

        await using var connection = await _db.ConnectionFactory.OpenConnectionAsync();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' ORDER BY name;";

        var actualTables = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            actualTables.Add(reader.GetString(0));
        }

        Assert.Equal(expectedTables, actualTables);
    }

    [Fact]
    public async Task InitializeAsync_IsIdempotentAndRecordsVersionOnce()
    {
        await _db.Migrator.InitializeAsync();
        await _db.Migrator.InitializeAsync();

        var version = await _db.Migrator.GetCurrentSchemaVersionAsync();
        Assert.Equal(11, version);

        await using var connection = await _db.ConnectionFactory.OpenConnectionAsync();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM SchemaMigrations;";
        var count = Convert.ToInt32(await cmd.ExecuteScalarAsync());
        Assert.Equal(11, count);
    }

    [Fact]
    public async Task OpenConnectionAsync_EnablesForeignKeysAndWalMode()
    {
        await using var connection = await _db.ConnectionFactory.OpenConnectionAsync();

        await using var fkCmd = connection.CreateCommand();
        fkCmd.CommandText = "PRAGMA foreign_keys;";
        Assert.Equal(1L, Convert.ToInt64(await fkCmd.ExecuteScalarAsync()));

        await using var journalCmd = connection.CreateCommand();
        journalCmd.CommandText = "PRAGMA journal_mode;";
        var journalMode = Convert.ToString(await journalCmd.ExecuteScalarAsync());
        Assert.Equal("wal", journalMode, ignoreCase: true);
    }

    [Fact]
    public async Task InitializeAsync_SeedsDefaultAppSettings()
    {
        Assert.Equal("19995", await _db.Settings.GetAsync("api.port"));
        Assert.Equal("Light", await _db.Settings.GetAsync("ui.theme"));
        Assert.Equal("11", await _db.Settings.GetAsync("app.schema_version"));
        Assert.Equal("30", await _db.Settings.GetAsync("trash.retention_days"));
    }

    [Fact]
    public void DatabaseMigrator_RejectsDuplicateMigrationVersions()
    {
        IDatabaseMigration[] duplicateMigrations =
        [
            new StubMigration(1, "First", (_, _) => Task.CompletedTask),
            new StubMigration(1, "Duplicate", (_, _) => Task.CompletedTask),
        ];

        Assert.Throws<InvalidOperationException>(() => new DatabaseMigrator(_db.ConnectionFactory, duplicateMigrations));
    }

    [Fact]
    public async Task V001ToV002Migration_PreservesExistingProfilesAndDefaultsResourceLimitJson()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ManagerProfileTests", Guid.NewGuid().ToString("N"));
        var dbPath = Path.Combine(tempDir, "upgrade.db");
        var factory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        try
        {
            // Initialize V001 only and seed a legacy profile row without ResourceLimitJson column.
            var v1Migrator = new DatabaseMigrator(factory, [new V001InitialSchema()]);
            await v1Migrator.InitializeAsync();
            Assert.Equal(1, await v1Migrator.GetCurrentSchemaVersionAsync());

            var legacyId = Guid.NewGuid();
            await using (var conn = await factory.OpenConnectionAsync())
            {
                await using var insertCmd = conn.CreateCommand();
                insertCmd.CommandText = """
                    INSERT INTO Profiles (
                        Id, Name, BrowserEngine, UserDataDir, FingerprintSeed, FingerprintJson,
                        ExtensionIdsJson, Status, CreatedAt, UpdatedAt
                    ) VALUES (
                        $id, 'Legacy V1 Profile', 'Chrome', '/tmp/legacy', 'seed-1', '{}',
                        '[]', 'Stopped', $now, $now
                    );
                    """;
                insertCmd.Parameters.AddWithValue("$id", legacyId.ToString("D"));
                insertCmd.Parameters.AddWithValue("$now", SqliteValueHelper.ToIsoUtc(DateTimeOffset.UtcNow));
                await insertCmd.ExecuteNonQueryAsync();
            }

            // Upgrade using default migrations (V001..V011).
            var fullMigrator = new DatabaseMigrator(factory);
            await fullMigrator.InitializeAsync();
            Assert.Equal(11, await fullMigrator.GetCurrentSchemaVersionAsync());

            var profileRepo = new ManagerProfile.Infrastructure.Data.Repositories.SqliteProfileRepository(factory);
            var migrated = await profileRepo.GetByIdAsync(legacyId);
            Assert.NotNull(migrated);
            Assert.Equal("Legacy V1 Profile", migrated.Name);
            Assert.Equal("{}", migrated.ResourceLimitJson);
            Assert.Equal("[]", migrated.StartupUrlsJson);
            Assert.Null(migrated.DeletedAtUtc);
            Assert.Equal("11", await new ManagerProfile.Infrastructure.Data.Repositories.SqliteAppSettingsRepository(factory).GetAsync("app.schema_version"));
        }
        finally
        {
            factory.ClearPools();
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task V003ToV004Migration_BackfillsLegacyStartupUrlSafely()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ManagerProfileTests", Guid.NewGuid().ToString("N"));
        var dbPath = Path.Combine(tempDir, "upgrade-v4.db");
        var factory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        try
        {
            var v3Migrator = new DatabaseMigrator(factory, [new V001InitialSchema(), new V002AddResourceLimits(), new V003AddAutomationScheduler()]);
            await v3Migrator.InitializeAsync();
            Assert.Equal(3, await v3Migrator.GetCurrentSchemaVersionAsync());

            var profileWithQuotes = Guid.NewGuid();
            var legacyUrl = "https://example.com/search?q=\"a'b\"&k=1";
            await using (var conn = await factory.OpenConnectionAsync())
            {
                await using var insertCmd = conn.CreateCommand();
                insertCmd.CommandText = """
                    INSERT INTO Profiles (
                        Id, Name, BrowserEngine, UserDataDir, FingerprintSeed, FingerprintJson,
                        ResourceLimitJson, ExtensionIdsJson, StartupUrl, Status, CreatedAt, UpdatedAt
                    ) VALUES (
                        $id, 'Legacy V3 URL', 'Chrome', '/tmp/v3', 'seed-v3', '{}',
                        '{}', '[]', $url, 'Stopped', $now, $now
                    );
                    """;
                insertCmd.Parameters.AddWithValue("$id", profileWithQuotes.ToString("D"));
                insertCmd.Parameters.AddWithValue("$url", legacyUrl);
                insertCmd.Parameters.AddWithValue("$now", SqliteValueHelper.ToIsoUtc(DateTimeOffset.UtcNow));
                await insertCmd.ExecuteNonQueryAsync();
            }

            var fullMigrator = new DatabaseMigrator(factory);
            await fullMigrator.InitializeAsync();
            Assert.Equal(11, await fullMigrator.GetCurrentSchemaVersionAsync());

            var repo = new ManagerProfile.Infrastructure.Data.Repositories.SqliteProfileRepository(factory);
            var migrated = await repo.GetByIdAsync(profileWithQuotes);
            Assert.NotNull(migrated);
            Assert.Equal(legacyUrl, migrated.StartupUrl);
            Assert.Equal([legacyUrl], ManagerProfile.Core.Launching.StartupUrlsHelper.Parse(migrated.StartupUrlsJson));
        }
        finally
        {
            factory.ClearPools();
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task InitializeAsync_RollsBackFailedMigrationAtomically()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ManagerProfileTests", Guid.NewGuid().ToString("N"));
        var dbPath = Path.Combine(tempDir, "rollback.db");
        var factory = new SqliteConnectionFactory(new SqliteOptions(dbPath));
        try
        {
            IDatabaseMigration[] migrations =
            [
                new V001InitialSchema(),
                new StubMigration(2, "BrokenMigration", async (conn, tx) =>
                {
                    await using var createCmd = conn.CreateCommand();
                    createCmd.Transaction = tx;
                    createCmd.CommandText = "CREATE TABLE ShouldRollback (Id INTEGER PRIMARY KEY);";
                    await createCmd.ExecuteNonQueryAsync();
                    throw new InvalidOperationException("Simulated failure");
                }),
            ];

            var migrator = new DatabaseMigrator(factory, migrations);
            await Assert.ThrowsAsync<InvalidOperationException>(() => migrator.InitializeAsync());

            Assert.Equal(1, await migrator.GetCurrentSchemaVersionAsync());
            await using var conn = await factory.OpenConnectionAsync();
            await using var checkCmd = conn.CreateCommand();
            checkCmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'ShouldRollback';";
            Assert.Equal(0L, Convert.ToInt64(await checkCmd.ExecuteScalarAsync()));
        }
        finally
        {
            factory.ClearPools();
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private sealed class StubMigration(int version, string name, Func<SqliteConnection, SqliteTransaction, Task> action) : IDatabaseMigration
    {
        public int Version => version;
        public string Name => name;

        public Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken)
            => action(connection, transaction);
    }
}
