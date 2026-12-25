using Meloberry.Application.Kernel;
using Microsoft.Data.Sqlite;

namespace Meloberry.Infrastructure.Kernel;

/// <summary>
/// Targeted SQLite connection pool clearing, WAL checkpointing, and sidecar cleanup helpers.
/// Always uses targeted <see cref="SqliteConnection.ClearPool"/> rather than global pool clearing.
/// </summary>
internal static class SqlitePoolCleaner
{
    public static void ClearPoolForDatabase(string dbPath)
    {
        if (string.IsNullOrWhiteSpace(dbPath))
            return;

        var fullPath = Path.GetFullPath(dbPath);
        using (var nonPooled = new SqliteConnection($"Data Source={fullPath};Pooling=False"))
            SqliteConnection.ClearPool(nonPooled);
        using (var pooled = new SqliteConnection($"Data Source={fullPath}"))
            SqliteConnection.ClearPool(pooled);
    }

    public static void ClearPoolsInDirectory(string directory, IKernelDiagnostics? diagnostics = null)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            return;

        try
        {
            foreach (var dbFile in Directory.EnumerateFiles(directory, "*.db", SearchOption.AllDirectories))
                ClearPoolForDatabase(dbFile);
        }
        catch (IOException ex)
        {
            diagnostics?.Record(
                KernelDiagnosticSeverity.Warning,
                nameof(SqlitePoolCleaner),
                $"Failed to enumerate SQLite databases in '{directory}' during pool cleanup.",
                ex);
        }
    }

    public static void CheckpointWalIfPresent(string dbPath, IKernelDiagnostics? diagnostics = null)
    {
        if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath) || !File.Exists(dbPath + "-wal"))
            return;

        try
        {
            using var conn = new SqliteConnection($"Data Source={Path.GetFullPath(dbPath)};Pooling=False");
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
            cmd.ExecuteNonQuery();
        }
        catch (Exception ex)
        {
            diagnostics?.Record(
                KernelDiagnosticSeverity.Warning,
                nameof(SqlitePoolCleaner),
                $"WAL checkpoint failed for '{dbPath}'; continuing with pool clear and sidecar cleanup.",
                ex);
        }
    }

    public static void DeleteSqliteSidecars(string dbPath, IKernelDiagnostics? diagnostics = null)
    {
        if (string.IsNullOrWhiteSpace(dbPath))
            return;

        foreach (var suffix in new[] { "-wal", "-shm", "-journal" })
        {
            var sidecar = dbPath + suffix;
            if (File.Exists(sidecar))
                FileIoRetry.TryDeleteFileWithRetry(sidecar, diagnostics, nameof(SqlitePoolCleaner));
        }
    }
}
