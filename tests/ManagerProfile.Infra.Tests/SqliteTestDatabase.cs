using ManagerProfile.Infrastructure.Data;
using ManagerProfile.Infrastructure.Data.Migrations;
using ManagerProfile.Infrastructure.Data.Repositories;

namespace ManagerProfile.Infra.Tests;

public sealed class SqliteTestDatabase : IAsyncLifetime
{
    public string TempDirectory { get; }
    public string DatabasePath { get; }
    public SqliteOptions Options { get; }
    public SqliteConnectionFactory ConnectionFactory { get; }
    public DatabaseMigrator Migrator { get; }
    public SqliteGroupRepository Groups { get; }
    public SqliteTagRepository Tags { get; }
    public SqliteProxyRepository Proxies { get; }
    public SqliteBrowserCoreRepository BrowserCores { get; }
    public SqliteExtensionRepository Extensions { get; }
    public SqliteProfileRepository Profiles { get; }
    public SqliteAppSettingsRepository Settings { get; }
    public SqlitePhoneProviderRepository PhoneProviders { get; }
    public SqlitePhoneProfileRepository PhoneProfiles { get; }

    public SqliteTestDatabase()
    {
        TempDirectory = Path.Combine(Path.GetTempPath(), "ManagerProfileTests", Guid.NewGuid().ToString("N"));
        DatabasePath = Path.Combine(TempDirectory, "test.db");
        Options = new SqliteOptions(DatabasePath);
        ConnectionFactory = new SqliteConnectionFactory(Options);
        Migrator = new DatabaseMigrator(ConnectionFactory);
        Groups = new SqliteGroupRepository(ConnectionFactory);
        Tags = new SqliteTagRepository(ConnectionFactory);
        Proxies = new SqliteProxyRepository(ConnectionFactory);
        BrowserCores = new SqliteBrowserCoreRepository(ConnectionFactory);
        Extensions = new SqliteExtensionRepository(ConnectionFactory);
        Profiles = new SqliteProfileRepository(ConnectionFactory);
        Settings = new SqliteAppSettingsRepository(ConnectionFactory);
        PhoneProviders = new SqlitePhoneProviderRepository(ConnectionFactory);
        PhoneProfiles = new SqlitePhoneProfileRepository(ConnectionFactory);
    }

    public Task InitializeAsync() => Migrator.InitializeAsync();

    public Task DisposeAsync()
    {
        ConnectionFactory.ClearPools();
        if (Directory.Exists(TempDirectory))
        {
            Directory.Delete(TempDirectory, recursive: true);
        }

        return Task.CompletedTask;
    }
}
