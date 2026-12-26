using Meloberry.Infrastructure.Kernel;
using Microsoft.Data.Sqlite;

namespace Meloberry.Infrastructure.Layouts;

public sealed class LayoutsAppSettingsSchemaContributor : IAppSettingsSchemaContributor
{
    public async Task EnsureSchemaAsync(SqliteConnection conn, CancellationToken cancellationToken = default)
    {
        bool tableExists = false;
        bool hasSparseColumn = false;
        await using (var checkCmd = conn.CreateCommand())
        {
            checkCmd.CommandText = "PRAGMA table_info(LayoutProfiles);";
            await using var reader = await checkCmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                tableExists = true;
                if (string.Equals(reader.GetString(1), "IsSparse", StringComparison.OrdinalIgnoreCase))
                    hasSparseColumn = true;
            }
        }

        // Pre-1.0 clean reset: drop legacy flattened LayoutProfiles rows so only sparse overrides persist.
        if (tableExists && !hasSparseColumn)
        {
            await using var dropCmd = conn.CreateCommand();
            dropCmd.CommandText = "DROP TABLE LayoutProfiles;";
            await dropCmd.ExecuteNonQueryAsync(cancellationToken);
        }

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS LayoutProfiles (
                TargetType TEXT PRIMARY KEY,
                PropertiesJson TEXT NOT NULL,
                UpdatedAtUtc TEXT NOT NULL,
                IsSparse INTEGER NOT NULL DEFAULT 1
            );
            """;
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }
}
