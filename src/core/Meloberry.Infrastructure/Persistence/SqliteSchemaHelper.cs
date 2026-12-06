using Microsoft.Data.Sqlite;

namespace Meloberry.Infrastructure.Persistence;

internal static class SqliteSchemaHelper
{
    public static async Task EnsureColumnsAsync(
        SqliteConnection conn,
        CancellationToken ct,
        string tableName,
        params (string Name, string SqlType)[] columns)
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var pragma = conn.CreateCommand())
        {
            pragma.CommandText = $"PRAGMA table_info({tableName});";
            await using var r = await pragma.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                existing.Add(r.GetString(1));
        }

        foreach (var (name, sqlType) in columns)
        {
            if (existing.Contains(name))
                continue;

            await using var alter = conn.CreateCommand();
            alter.CommandText = $"ALTER TABLE {tableName} ADD COLUMN {name} {sqlType};";
            await alter.ExecuteNonQueryAsync(ct);
        }
    }
}
