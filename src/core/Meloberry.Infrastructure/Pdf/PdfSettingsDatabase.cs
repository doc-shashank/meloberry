using Microsoft.Data.Sqlite;

namespace Meloberry.Infrastructure.Pdf;

/// <summary>
/// Disposable SQLite cache index helper for <c>pdf_cache/index.db</c> (stores only DocumentRegistry and FigureEntityIndex;
/// user PDF extraction defaults and ONNX model settings live in shared <c>app_settings.db</c>).
/// </summary>
public sealed class PdfSettingsDatabase(PdfInfrastructureOptions options)
{
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private volatile bool _initialized;

    public async Task EnsureInitializedAsync(CancellationToken cancellationToken = default)
    {
        if (_initialized && File.Exists(options.PdfCacheIndexDbPath)) return;

        await _initLock.WaitAsync(cancellationToken);
        try
        {
            if (_initialized && File.Exists(options.PdfCacheIndexDbPath)) return;

            Directory.CreateDirectory(options.PdfCacheDirectory);

            await using var conn = OpenSettingsConnection();
            await conn.OpenAsync(cancellationToken);
            await ConfigurePragmasAsync(conn, cancellationToken, enableWal: true);

            await DropTableIfMissingColumnsAsync(
                conn,
                "DocumentRegistry",
                ["DocumentId", "Title", "PageCount", "FigureCount", "ModelName", "ConfidenceThreshold", "DbPath", "StorageDirectory", "IngestedAtUtc", "WorkspaceMode", "VocabPrimaryPrefix", "SourceCanonicalPath", "SourceSha256", "SourceFileSizeBytes", "SourceLastWriteTimeUtc"],
                cancellationToken);

            await using var cmd = conn.CreateCommand();
            cmd.CommandText =
                """
                CREATE TABLE IF NOT EXISTS DocumentRegistry (
                    DocumentId TEXT PRIMARY KEY, Title TEXT NOT NULL, PageCount INTEGER NOT NULL, FigureCount INTEGER NOT NULL,
                    ModelName TEXT NOT NULL, ConfidenceThreshold REAL NOT NULL, DbPath TEXT NOT NULL,
                    StorageDirectory TEXT NOT NULL, IngestedAtUtc TEXT NOT NULL, WorkspaceMode TEXT NOT NULL DEFAULT 'standard',
                    VocabPrimaryPrefix TEXT NULL, SourceCanonicalPath TEXT NULL, SourceSha256 TEXT NULL,
                    SourceFileSizeBytes INTEGER NULL, SourceLastWriteTimeUtc TEXT NULL
                );
                CREATE TABLE IF NOT EXISTS FigureEntityIndex (FigureId TEXT PRIMARY KEY, DocumentId TEXT NOT NULL);
                """;
            await cmd.ExecuteNonQueryAsync(cancellationToken);
            _initialized = true;
        }
        finally
        {
            _initLock.Release();
        }
    }

    public SqliteConnection OpenSettingsConnection() =>
        new(new SqliteConnectionStringBuilder
        {
            DataSource = options.PdfCacheIndexDbPath,
            Pooling = false,
            DefaultTimeout = 5
        }.ToString());

    internal static async Task ExecuteNonQueryAsync(
        SqliteConnection conn, SqliteTransaction? tx, string sql, CancellationToken ct, params (string Name, object? Value)[] parameters)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters)
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    internal static async Task ConfigurePragmasAsync(SqliteConnection conn, CancellationToken ct, bool enableWal = true)
    {
        string sql = enableWal
            ? "PRAGMA busy_timeout = 5000; PRAGMA journal_mode = WAL;"
            : "PRAGMA busy_timeout = 5000;";
        await ExecuteNonQueryAsync(conn, null, sql, ct);
    }

    private static async Task DropTableIfMissingColumnsAsync(
        SqliteConnection conn,
        string tableName,
        IReadOnlyList<string> requiredColumns,
        CancellationToken ct)
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = $"PRAGMA table_info({tableName});";
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                if (!reader.IsDBNull(1))
                    existing.Add(reader.GetString(1));
            }
        }

        if (existing.Count == 0)
            return;

        if (requiredColumns.Any(col => !existing.Contains(col)))
            await ExecuteNonQueryAsync(conn, null, $"DROP TABLE IF EXISTS {tableName};", ct);
    }
}
