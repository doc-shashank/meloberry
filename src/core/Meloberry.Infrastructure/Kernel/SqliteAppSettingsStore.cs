using Microsoft.Data.Sqlite;

namespace Meloberry.Infrastructure.Kernel;

public sealed class SqliteAppSettingsStore(MeloberryStorageOptions options)
{
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private bool _initialized;

    public async Task EnsureInitializedAsync(CancellationToken cancellationToken = default)
    {
        if (_initialized && File.Exists(options.AppSettingsDbPath)) return;
        await _initLock.WaitAsync(cancellationToken);
        try
        {
            Directory.CreateDirectory(options.AppDataDirectory);
            await using var conn = OpenAppConnection();
            await conn.OpenAsync(cancellationToken);
            await ConfigureBusyTimeoutAsync(conn, cancellationToken);
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = """
                    CREATE TABLE IF NOT EXISTS LayoutProfiles (TargetType TEXT PRIMARY KEY, PropertiesJson TEXT NOT NULL, UpdatedAtUtc TEXT NOT NULL);
                    CREATE TABLE IF NOT EXISTS WorkspaceRegistry (WorkspaceId TEXT PRIMARY KEY, Kind TEXT NOT NULL, SubType TEXT NOT NULL, DbPath TEXT NOT NULL, StorageDirectory TEXT NOT NULL, UpdatedAtUtc TEXT NOT NULL, ItemCount INTEGER NULL, DbLastWriteUtc TEXT NULL);
                    CREATE TABLE IF NOT EXISTS EntityIndex (EntityId TEXT NOT NULL, WorkspaceId TEXT NOT NULL, PRIMARY KEY (EntityId, WorkspaceId));
                    CREATE INDEX IF NOT EXISTS IX_EntityIndex_EntityId ON EntityIndex(EntityId);
                    CREATE INDEX IF NOT EXISTS IX_EntityIndex_WorkspaceId ON EntityIndex(WorkspaceId);
                    """;
                await cmd.ExecuteNonQueryAsync(cancellationToken);
            }
            await EnsureWorkspaceRegistryColumnsAsync(conn, cancellationToken);
            await EnsureEntityIndexCompositePrimaryKeyAsync(conn, cancellationToken);
            _initialized = true;
        }
        finally
        {
            _initLock.Release();
        }
    }

    public async Task<SqliteConnection> OpenConfiguredAppConnectionAsync(CancellationToken ct = default)
    {
        var conn = OpenAppConnection();
        await conn.OpenAsync(ct);
        await ConfigureBusyTimeoutAsync(conn, ct);
        return conn;
    }

    public SqliteConnection OpenAppConnection() => new($"Data Source={options.AppSettingsDbPath};Pooling=False");

    private static async Task EnsureEntityIndexCompositePrimaryKeyAsync(SqliteConnection conn, CancellationToken ct)
    {
        bool workspaceIdInPk = false;
        await using (var infoCmd = conn.CreateCommand())
        {
            infoCmd.CommandText = "PRAGMA table_info(EntityIndex);";
            await using var reader = await infoCmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var colName = reader.GetString(1);
                var pkOrdinal = reader.GetInt32(5);
                if (string.Equals(colName, "WorkspaceId", StringComparison.OrdinalIgnoreCase) && pkOrdinal > 0)
                {
                    workspaceIdInPk = true;
                    break;
                }
            }
        }

        if (workspaceIdInPk)
            return;

        await using var tx = await conn.BeginTransactionAsync(ct);
        await using (var migrate = conn.CreateCommand())
        {
            migrate.Transaction = (SqliteTransaction)tx;
            migrate.CommandText = """
                CREATE TABLE EntityIndex_v2 (EntityId TEXT NOT NULL, WorkspaceId TEXT NOT NULL, PRIMARY KEY (EntityId, WorkspaceId));
                INSERT OR IGNORE INTO EntityIndex_v2 (EntityId, WorkspaceId) SELECT EntityId, WorkspaceId FROM EntityIndex;
                DROP TABLE EntityIndex;
                ALTER TABLE EntityIndex_v2 RENAME TO EntityIndex;
                CREATE INDEX IF NOT EXISTS IX_EntityIndex_EntityId ON EntityIndex(EntityId);
                CREATE INDEX IF NOT EXISTS IX_EntityIndex_WorkspaceId ON EntityIndex(WorkspaceId);
                """;
            await migrate.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
    }

    private static Task EnsureWorkspaceRegistryColumnsAsync(SqliteConnection conn, CancellationToken ct) =>
        SqliteSchemaHelper.EnsureColumnsAsync(
            conn,
            ct,
            "WorkspaceRegistry",
            ("ItemCount", "INTEGER NULL"),
            ("DbLastWriteUtc", "TEXT NULL"));

    private static async Task ConfigureBusyTimeoutAsync(SqliteConnection conn, CancellationToken ct)
    {
        await using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout = 5000;";
        await pragma.ExecuteNonQueryAsync(ct);
    }
}
