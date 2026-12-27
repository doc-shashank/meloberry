using Meloberry.Infrastructure.Kernel;
using Microsoft.Data.Sqlite;

namespace Meloberry.Infrastructure.Workspaces;

public sealed class WorkspacesAppSettingsSchemaContributor : IAppSettingsSchemaContributor
{
    public async Task EnsureSchemaAsync(SqliteConnection conn, CancellationToken cancellationToken = default)
    {
        bool needsReset = false;
        await using (var checkCmd = conn.CreateCommand())
        {
            checkCmd.CommandText = "PRAGMA table_info(WorkspaceRegistry);";
            await using var r = await checkCmd.ExecuteReaderAsync(cancellationToken);
            bool tableExists = false;
            bool hasSubject = false;
            bool hasTopic = false;
            bool hasPendingSpecCount = false;
            while (await r.ReadAsync(cancellationToken))
            {
                tableExists = true;
                var col = r.GetString(1);
                if (string.Equals(col, "Subject", StringComparison.OrdinalIgnoreCase))
                    hasSubject = true;
                else if (string.Equals(col, "Topic", StringComparison.OrdinalIgnoreCase))
                    hasTopic = true;
                else if (string.Equals(col, "PendingSpecCount", StringComparison.OrdinalIgnoreCase))
                    hasPendingSpecCount = true;
            }
            if (tableExists && (!hasSubject || !hasTopic || !hasPendingSpecCount))
                needsReset = true;
        }

        if (needsReset)
        {
            await using var dropCmd = conn.CreateCommand();
            dropCmd.CommandText = "DROP TABLE IF EXISTS WorkspaceRegistry;";
            await dropCmd.ExecuteNonQueryAsync(cancellationToken);
        }

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS WorkspaceRegistry (
                WorkspaceId TEXT PRIMARY KEY,
                Title TEXT NULL,
                Description TEXT NULL,
                Subject TEXT NOT NULL DEFAULT '',
                Topic TEXT NOT NULL DEFAULT '',
                Status TEXT NOT NULL DEFAULT 'Active',
                LastError TEXT NULL,
                DbPath TEXT NOT NULL,
                StorageDirectory TEXT NOT NULL,
                CreatedAtUtc TEXT NOT NULL,
                UpdatedAtUtc TEXT NOT NULL,
                ArticleCount INTEGER NOT NULL DEFAULT 0,
                QuestionCount INTEGER NOT NULL DEFAULT 0,
                ItemCount INTEGER NOT NULL DEFAULT 0,
                PendingSpecCount INTEGER NOT NULL DEFAULT 0,
                DbLastWriteUtc TEXT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_WorkspaceRegistry_UpdatedAtUtc ON WorkspaceRegistry(UpdatedAtUtc DESC);
            CREATE INDEX IF NOT EXISTS IX_WorkspaceRegistry_Taxonomy ON WorkspaceRegistry(Subject, Topic);
            CREATE TABLE IF NOT EXISTS TaxonomySubjects (
                Id TEXT PRIMARY KEY,
                Name TEXT NOT NULL,
                NormalizedName TEXT NOT NULL UNIQUE,
                Status TEXT NOT NULL DEFAULT 'Active',
                CreatedAtUtc TEXT NOT NULL,
                UpdatedAtUtc TEXT NOT NULL,
                OrphanedAtUtc TEXT NULL
            );
            CREATE TABLE IF NOT EXISTS TaxonomyTopics (
                Id TEXT PRIMARY KEY,
                SubjectId TEXT NOT NULL,
                Name TEXT NOT NULL,
                NormalizedName TEXT NOT NULL,
                Status TEXT NOT NULL DEFAULT 'Active',
                CreatedAtUtc TEXT NOT NULL,
                UpdatedAtUtc TEXT NOT NULL,
                OrphanedAtUtc TEXT NULL,
                UNIQUE(SubjectId, NormalizedName),
                FOREIGN KEY(SubjectId) REFERENCES TaxonomySubjects(Id) ON DELETE CASCADE
            );
            CREATE INDEX IF NOT EXISTS IX_TaxonomyTopics_SubjectId ON TaxonomyTopics(SubjectId);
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
