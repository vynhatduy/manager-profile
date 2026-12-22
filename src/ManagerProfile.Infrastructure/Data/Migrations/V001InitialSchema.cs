using Microsoft.Data.Sqlite;

namespace ManagerProfile.Infrastructure.Data.Migrations;

public sealed class V001InitialSchema : IDatabaseMigration
{
    public int Version => 1;
    public string Name => "InitialSchema";

    public async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS Groups (
                Id TEXT PRIMARY KEY NOT NULL,
                Name TEXT NOT NULL UNIQUE COLLATE NOCASE,
                Description TEXT NULL,
                Color TEXT NULL,
                SortOrder INTEGER NOT NULL DEFAULT 0,
                CreatedAt TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS Tags (
                Id TEXT PRIMARY KEY NOT NULL,
                Name TEXT NOT NULL UNIQUE COLLATE NOCASE,
                Color TEXT NULL,
                CreatedAt TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS Proxies (
                Id TEXT PRIMARY KEY NOT NULL,
                Name TEXT NULL,
                ProxyType TEXT NOT NULL,
                Host TEXT NOT NULL,
                Port INTEGER NOT NULL CHECK (Port BETWEEN 0 AND 65535),
                Username TEXT NULL,
                Password TEXT NULL,
                CountryCode TEXT NULL,
                Timezone TEXT NULL,
                Locale TEXT NULL,
                LastIp TEXT NULL,
                LatencyMs INTEGER NULL CHECK (LatencyMs IS NULL OR LatencyMs >= 0),
                Status TEXT NOT NULL DEFAULT 'Unknown',
                LastCheckedAt TEXT NULL,
                CreatedAt TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS BrowserCores (
                Id TEXT PRIMARY KEY NOT NULL,
                Name TEXT NOT NULL,
                EngineType TEXT NOT NULL,
                Version TEXT NOT NULL,
                ExecutablePath TEXT NOT NULL,
                InstallDirectory TEXT NULL,
                ChecksumSha256 TEXT NULL,
                IsSystemBrowser INTEGER NOT NULL DEFAULT 0 CHECK (IsSystemBrowser IN (0, 1)),
                IsDefault INTEGER NOT NULL DEFAULT 0 CHECK (IsDefault IN (0, 1)),
                IsInstalled INTEGER NOT NULL DEFAULT 1 CHECK (IsInstalled IN (0, 1)),
                InstalledAt TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS Extensions (
                Id TEXT PRIMARY KEY NOT NULL,
                Name TEXT NOT NULL,
                Version TEXT NULL,
                Path TEXT NOT NULL,
                Description TEXT NULL,
                IsEnabledByDefault INTEGER NOT NULL DEFAULT 0 CHECK (IsEnabledByDefault IN (0, 1)),
                CreatedAt TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS Profiles (
                Id TEXT PRIMARY KEY NOT NULL,
                Name TEXT NOT NULL,
                GroupId TEXT NULL,
                ProxyId TEXT NULL,
                BrowserCoreId TEXT NULL,
                BrowserEngine TEXT NOT NULL,
                UserDataDir TEXT NOT NULL,
                FingerprintSeed TEXT NOT NULL,
                FingerprintJson TEXT NOT NULL DEFAULT '{}',
                ExtensionIdsJson TEXT NOT NULL DEFAULT '[]',
                StartupUrl TEXT NULL,
                Notes TEXT NULL,
                Status TEXT NOT NULL DEFAULT 'Stopped',
                LastStartedAt TEXT NULL,
                LastStoppedAt TEXT NULL,
                CreatedAt TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL,
                FOREIGN KEY (GroupId) REFERENCES Groups(Id) ON DELETE SET NULL,
                FOREIGN KEY (ProxyId) REFERENCES Proxies(Id) ON DELETE SET NULL,
                FOREIGN KEY (BrowserCoreId) REFERENCES BrowserCores(Id) ON DELETE SET NULL
            );

            CREATE TABLE IF NOT EXISTS ProfileTags (
                ProfileId TEXT NOT NULL,
                TagId TEXT NOT NULL,
                PRIMARY KEY (ProfileId, TagId),
                FOREIGN KEY (ProfileId) REFERENCES Profiles(Id) ON DELETE CASCADE,
                FOREIGN KEY (TagId) REFERENCES Tags(Id) ON DELETE CASCADE
            );

            CREATE TABLE IF NOT EXISTS AppSettings (
                Key TEXT PRIMARY KEY NOT NULL,
                Value TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS IX_Profiles_GroupId ON Profiles(GroupId);
            CREATE INDEX IF NOT EXISTS IX_Profiles_ProxyId ON Profiles(ProxyId);
            CREATE INDEX IF NOT EXISTS IX_Profiles_BrowserCoreId ON Profiles(BrowserCoreId);
            CREATE INDEX IF NOT EXISTS IX_Profiles_BrowserEngine ON Profiles(BrowserEngine);
            CREATE INDEX IF NOT EXISTS IX_Profiles_Status ON Profiles(Status);
            CREATE INDEX IF NOT EXISTS IX_ProfileTags_TagId ON ProfileTags(TagId);
            CREATE INDEX IF NOT EXISTS IX_Proxies_Status ON Proxies(Status);
            CREATE INDEX IF NOT EXISTS IX_BrowserCores_EngineType ON BrowserCores(EngineType);

            INSERT OR IGNORE INTO AppSettings (Key, Value, UpdatedAt) VALUES
                ('api.port', '19995', $now),
                ('ui.theme', 'Light', $now),
                ('app.schema_version', '1', $now);
            """;
        command.Parameters.AddWithValue("$now", SqliteValueHelper.ToIsoUtc(DateTimeOffset.UtcNow));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
