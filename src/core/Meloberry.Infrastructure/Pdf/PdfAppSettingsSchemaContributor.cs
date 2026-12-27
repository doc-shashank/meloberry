using Meloberry.Infrastructure.Kernel;
using Microsoft.Data.Sqlite;

namespace Meloberry.Infrastructure.Pdf;

/// <summary>
/// Registers PDF extraction defaults and active DocLayout-YOLO model configuration tables
/// in the shared <c>app_settings.db</c> database.
/// </summary>
public sealed class PdfAppSettingsSchemaContributor : IAppSettingsSchemaContributor
{
    public async Task EnsureSchemaAsync(SqliteConnection conn, CancellationToken cancellationToken = default)
    {
        await DropTableIfMissingColumnsAsync(
            conn,
            "PdfModelConfig",
            ["Id", "ModelName", "ModelPath", "IsBuiltIn", "ConfidenceThreshold", "IouThreshold", "InputWidth", "InputHeight", "OpsetVersion", "IrVersion", "SupportedClassesJson", "CatalogModelId", "UpdatedAtUtc"],
            cancellationToken);

        await DropTableIfMissingColumnsAsync(
            conn,
            "PdfDefaultSettings",
            ["Id", "SettingsJson", "UpdatedAtUtc"],
            cancellationToken);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText =
            """
            CREATE TABLE IF NOT EXISTS PdfModelConfig (
                Id INTEGER PRIMARY KEY CHECK (Id = 1),
                ModelName TEXT NOT NULL,
                ModelPath TEXT NOT NULL,
                IsBuiltIn INTEGER NOT NULL DEFAULT 0,
                ConfidenceThreshold REAL NOT NULL DEFAULT 0.35,
                IouThreshold REAL NOT NULL DEFAULT 0.45,
                InputWidth INTEGER NOT NULL DEFAULT 640,
                InputHeight INTEGER NOT NULL DEFAULT 640,
                OpsetVersion INTEGER NOT NULL DEFAULT 17,
                IrVersion INTEGER NOT NULL DEFAULT 9,
                SupportedClassesJson TEXT NULL,
                CatalogModelId TEXT NULL,
                UpdatedAtUtc TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS PdfDefaultSettings (
                Id INTEGER PRIMARY KEY CHECK (Id = 1),
                SettingsJson TEXT NOT NULL,
                UpdatedAtUtc TEXT NOT NULL
            );
            """;
        await cmd.ExecuteNonQueryAsync(cancellationToken);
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
        {
            await using var drop = conn.CreateCommand();
            drop.CommandText = $"DROP TABLE IF EXISTS {tableName};";
            await drop.ExecuteNonQueryAsync(ct);
        }
    }
}
