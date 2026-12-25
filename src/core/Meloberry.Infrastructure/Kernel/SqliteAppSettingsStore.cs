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
                cmd.CommandText = "PRAGMA table_info(VaultAssets);";
                bool hasRows = false;
                bool hasPdfCacheKey = false;
                await using (var r = await cmd.ExecuteReaderAsync(cancellationToken))
                {
                    while (await r.ReadAsync(cancellationToken))
                    {
                        hasRows = true;
                        if (!r.IsDBNull(1) && string.Equals(r.GetString(1), "PdfCacheKey", StringComparison.OrdinalIgnoreCase))
                            hasPdfCacheKey = true;
                    }
                }
                if (hasRows && !hasPdfCacheKey)
                {
                    await using var drop = conn.CreateCommand();
                    drop.CommandText = "DROP TABLE IF EXISTS VaultAssets;";
                    await drop.ExecuteNonQueryAsync(cancellationToken);
                }
            }
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = """
                    CREATE TABLE IF NOT EXISTS LayoutProfiles (TargetType TEXT PRIMARY KEY, PropertiesJson TEXT NOT NULL, UpdatedAtUtc TEXT NOT NULL);
                    CREATE TABLE IF NOT EXISTS WorkspaceRegistry (
                        WorkspaceId TEXT PRIMARY KEY,
                        Title TEXT NULL,
                        Description TEXT NULL,
                        Status TEXT NOT NULL DEFAULT 'Published',
                        LastError TEXT NULL,
                        DbPath TEXT NOT NULL,
                        StorageDirectory TEXT NOT NULL,
                        CreatedAtUtc TEXT NOT NULL,
                        UpdatedAtUtc TEXT NOT NULL,
                        ArticleCount INTEGER NOT NULL DEFAULT 0,
                        QuestionCount INTEGER NOT NULL DEFAULT 0,
                        ItemCount INTEGER NOT NULL DEFAULT 0,
                        DbLastWriteUtc TEXT NULL
                    );
                    CREATE INDEX IF NOT EXISTS IX_WorkspaceRegistry_UpdatedAtUtc ON WorkspaceRegistry(UpdatedAtUtc DESC);
                    CREATE TABLE IF NOT EXISTS VaultAssets (
                        Sha256 TEXT PRIMARY KEY,
                        Extension TEXT NOT NULL,
                        MediaKind TEXT NOT NULL,
                        ByteLength INTEGER NOT NULL,
                        CreatedAtUtc TEXT NOT NULL,
                        PdfCacheKey TEXT NULL
                    );
                    CREATE TABLE IF NOT EXISTS SessionAssetLinks (
                        SessionId TEXT NOT NULL,
                        AssetAlias TEXT NOT NULL,
                        Sha256 TEXT NOT NULL,
                        DisplayName TEXT NOT NULL,
                        Role TEXT NOT NULL DEFAULT 'asset',
                        LinkedAtUtc TEXT NOT NULL,
                        PRIMARY KEY (SessionId, AssetAlias)
                    );
                    CREATE INDEX IF NOT EXISTS IX_SessionAssetLinks_Sha256 ON SessionAssetLinks(Sha256);
                    CREATE TABLE IF NOT EXISTS GuiPresenceHint (
                        Id INTEGER PRIMARY KEY CHECK (Id = 1),
                        SessionId TEXT NULL,
                        ProcessId INTEGER NULL,
                        UpdatedAtUtc TEXT NOT NULL
                    );
                    """;
                await cmd.ExecuteNonQueryAsync(cancellationToken);
            }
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

    private static async Task ConfigureBusyTimeoutAsync(SqliteConnection conn, CancellationToken ct)
    {
        await using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout = 5000;";
        await pragma.ExecuteNonQueryAsync(ct);
    }
}
