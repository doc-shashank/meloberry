using Meloberry.Infrastructure.Kernel;
using Microsoft.Data.Sqlite;

namespace Meloberry.Infrastructure.Workspaces;

public sealed class WorkspacesAppSettingsSchemaContributor : IAppSettingsSchemaContributor
{
    public async Task EnsureSchemaAsync(SqliteConnection conn, CancellationToken cancellationToken = default)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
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
            CREATE TABLE IF NOT EXISTS GuiPresenceHint (
                Id INTEGER PRIMARY KEY CHECK (Id = 1),
                SessionId TEXT NULL,
                ProcessId INTEGER NULL,
                UpdatedAtUtc TEXT NOT NULL
            );
            """;
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }
}
