using System.Diagnostics;
using System.Globalization;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Infrastructure.Kernel;
using Microsoft.Data.Sqlite;

namespace Meloberry.Infrastructure.Workspaces;

public sealed record WorkspaceCatalogRow(
    string WorkspaceId,
    string? Title,
    string? Description,
    string Status,
    string? LastError,
    string DbPath,
    string StorageDirectory,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    int ArticleCount,
    int QuestionCount,
    int ItemCount,
    string? DbLastWriteUtc);

public sealed class SqliteWorkspaceCatalogStore(SqliteAppSettingsStore appRegistry)
{
    public async Task UpsertPublishedSessionAsync(
        StudySession session,
        string dbPath,
        CancellationToken cancellationToken = default)
    {
        await appRegistry.EnsureInitializedAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow.ToString("O");
        string? dbLastWriteUtc = File.Exists(dbPath) ? File.GetLastWriteTimeUtc(dbPath).ToString("O") : null;
        int articleCount = session.Components.Count(c => c.Kind == ComponentKind.Article);
        int questionCount = session.Components.Where(c => c.Quiz is not null).Sum(c => c.Quiz!.Questions.Count);
        int itemCount = session.Components.Count;

        await using var conn = await appRegistry.OpenConfiguredAppConnectionAsync(cancellationToken);
        await ExecAsync(conn, null, "PRAGMA synchronous = NORMAL;", cancellationToken);
        await ExecAsync(
            conn,
            null,
            """
            INSERT INTO WorkspaceRegistry (
                WorkspaceId, Title, Description, Status, LastError, DbPath, StorageDirectory,
                CreatedAtUtc, UpdatedAtUtc, ArticleCount, QuestionCount, ItemCount, DbLastWriteUtc
            )
            VALUES ($id, $title, $desc, 'Published', NULL, $db, $sd, $now, $now, $articles, $questions, $items, $mtime)
            ON CONFLICT(WorkspaceId) DO UPDATE SET
                Title = excluded.Title,
                Description = excluded.Description,
                Status = 'Published',
                LastError = NULL,
                DbPath = excluded.DbPath,
                StorageDirectory = excluded.StorageDirectory,
                UpdatedAtUtc = excluded.UpdatedAtUtc,
                ArticleCount = excluded.ArticleCount,
                QuestionCount = excluded.QuestionCount,
                ItemCount = excluded.ItemCount,
                DbLastWriteUtc = excluded.DbLastWriteUtc;
            """,
            cancellationToken,
            ("$id", session.Id),
            ("$title", session.Name),
            ("$desc", session.Description),
            ("$db", dbPath),
            ("$sd", session.WorkingDirectory),
            ("$now", now),
            ("$articles", articleCount),
            ("$questions", questionCount),
            ("$items", itemCount),
            ("$mtime", dbLastWriteUtc));
    }

    public async Task UpsertDraftSessionAsync(
        string sessionId,
        string? title,
        string? description,
        string storageDirectory,
        int articleCount,
        int questionCount,
        CancellationToken cancellationToken = default)
    {
        await appRegistry.EnsureInitializedAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow.ToString("O");
        var dbPath = Path.Combine(storageDirectory, $"{sessionId}.db");
        bool hasPublishedDb = File.Exists(dbPath);
        string status = hasPublishedDb ? "Published" : "Draft";
        string? dbLastWriteUtc = hasPublishedDb ? File.GetLastWriteTimeUtc(dbPath).ToString("O") : null;
        int itemCount = articleCount + (questionCount > 0 ? 1 : 0);

        await using var conn = await appRegistry.OpenConfiguredAppConnectionAsync(cancellationToken);
        await ExecAsync(conn, null, "PRAGMA synchronous = NORMAL;", cancellationToken);
        await ExecAsync(
            conn,
            null,
            """
            INSERT INTO WorkspaceRegistry (
                WorkspaceId, Title, Description, Status, LastError, DbPath, StorageDirectory,
                CreatedAtUtc, UpdatedAtUtc, ArticleCount, QuestionCount, ItemCount, DbLastWriteUtc
            )
            VALUES ($id, $title, $desc, $status, NULL, $db, $sd, $now, $now, $articles, $questions, $items, $mtime)
            ON CONFLICT(WorkspaceId) DO UPDATE SET
                Title = COALESCE(excluded.Title, WorkspaceRegistry.Title),
                Description = COALESCE(excluded.Description, WorkspaceRegistry.Description),
                Status = CASE
                    WHEN WorkspaceRegistry.Status = 'Damaged' THEN WorkspaceRegistry.Status
                    WHEN $hasDb = 1 THEN 'Published'
                    ELSE 'Draft'
                END,
                DbPath = excluded.DbPath,
                StorageDirectory = excluded.StorageDirectory,
                UpdatedAtUtc = excluded.UpdatedAtUtc,
                ArticleCount = excluded.ArticleCount,
                QuestionCount = excluded.QuestionCount,
                ItemCount = CASE WHEN $hasDb = 1 THEN WorkspaceRegistry.ItemCount ELSE excluded.ItemCount END,
                DbLastWriteUtc = COALESCE(excluded.DbLastWriteUtc, WorkspaceRegistry.DbLastWriteUtc);
            """,
            cancellationToken,
            ("$id", sessionId),
            ("$title", title),
            ("$desc", description),
            ("$status", status),
            ("$db", dbPath),
            ("$sd", storageDirectory),
            ("$now", now),
            ("$articles", articleCount),
            ("$questions", questionCount),
            ("$items", itemCount),
            ("$mtime", dbLastWriteUtc),
            ("$hasDb", hasPublishedDb ? 1 : 0));
    }

    public async Task<WorkspaceCatalogRow?> GetRowAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        await appRegistry.EnsureInitializedAsync(cancellationToken);
        await using var conn = await appRegistry.OpenConfiguredAppConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT WorkspaceId, Title, Description, Status, LastError, DbPath, StorageDirectory,
                   CreatedAtUtc, UpdatedAtUtc, ArticleCount, QuestionCount, ItemCount, DbLastWriteUtc
            FROM WorkspaceRegistry
            WHERE WorkspaceId = $id;
            """;
        cmd.Parameters.AddWithValue("$id", sessionId);

        await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
        return await r.ReadAsync(cancellationToken) ? ReadRow(r) : null;
    }

    public async Task<IReadOnlyList<WorkspaceCatalogRow>> ListRowsAsync(
        int? limit = null,
        CancellationToken cancellationToken = default)
    {
        await appRegistry.EnsureInitializedAsync(cancellationToken);
        var rows = new List<WorkspaceCatalogRow>();
        await using var conn = await appRegistry.OpenConfiguredAppConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = limit.HasValue && limit.Value > 0
            ? """
              SELECT WorkspaceId, Title, Description, Status, LastError, DbPath, StorageDirectory,
                     CreatedAtUtc, UpdatedAtUtc, ArticleCount, QuestionCount, ItemCount, DbLastWriteUtc
              FROM WorkspaceRegistry
              ORDER BY UpdatedAtUtc DESC, WorkspaceId DESC
              LIMIT $limit;
              """
            : """
              SELECT WorkspaceId, Title, Description, Status, LastError, DbPath, StorageDirectory,
                     CreatedAtUtc, UpdatedAtUtc, ArticleCount, QuestionCount, ItemCount, DbLastWriteUtc
              FROM WorkspaceRegistry
              ORDER BY UpdatedAtUtc DESC, WorkspaceId DESC;
              """;
        if (limit.HasValue && limit.Value > 0)
            cmd.Parameters.AddWithValue("$limit", limit.Value);

        await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await r.ReadAsync(cancellationToken))
            rows.Add(ReadRow(r));

        return rows;
    }

    public async Task UpdateTitleAndDescriptionAsync(
        string sessionId,
        string title,
        string? description,
        string? dbLastWriteUtc,
        CancellationToken cancellationToken = default)
    {
        await appRegistry.EnsureInitializedAsync(cancellationToken);
        await using var conn = await appRegistry.OpenConfiguredAppConnectionAsync(cancellationToken);
        await ExecAsync(
            conn,
            null,
            """
            UPDATE WorkspaceRegistry
            SET Title = $title,
                Description = $desc,
                UpdatedAtUtc = $now,
                DbLastWriteUtc = COALESCE($mtime, DbLastWriteUtc)
            WHERE WorkspaceId = $id;
            """,
            cancellationToken,
            ("$id", sessionId),
            ("$title", title),
            ("$desc", description),
            ("$now", DateTimeOffset.UtcNow.ToString("O")),
            ("$mtime", dbLastWriteUtc));
    }

    public async Task MarkDamagedAsync(
        string sessionId,
        string errorMessage,
        CancellationToken cancellationToken = default)
    {
        await appRegistry.EnsureInitializedAsync(cancellationToken);
        await using var conn = await appRegistry.OpenConfiguredAppConnectionAsync(cancellationToken);
        await ExecAsync(
            conn,
            null,
            """
            UPDATE WorkspaceRegistry
            SET Status = 'Damaged',
                LastError = $err,
                UpdatedAtUtc = $now
            WHERE WorkspaceId = $id;
            """,
            cancellationToken,
            ("$id", sessionId),
            ("$err", errorMessage),
            ("$now", DateTimeOffset.UtcNow.ToString("O")));
    }

    public async Task DeleteEntryAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        await appRegistry.EnsureInitializedAsync(cancellationToken);
        await using var conn = await appRegistry.OpenConfiguredAppConnectionAsync(cancellationToken);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(cancellationToken);
        await ExecAsync(conn, tx, "DELETE FROM WorkspaceRegistry WHERE WorkspaceId = $id;", cancellationToken, ("$id", sessionId));
        await ExecAsync(conn, tx, "UPDATE GuiPresenceHint SET SessionId = NULL, UpdatedAtUtc = $now WHERE Id = 1 AND SessionId = $id;", cancellationToken, ("$id", sessionId), ("$now", DateTimeOffset.UtcNow.ToString("O")));
        await tx.CommitAsync(cancellationToken);
    }

    public async Task SetGuiPresenceHintAsync(
        string? sessionId,
        int processId,
        CancellationToken cancellationToken = default)
    {
        await appRegistry.EnsureInitializedAsync(cancellationToken);
        await using var conn = await appRegistry.OpenConfiguredAppConnectionAsync(cancellationToken);
        await ExecAsync(
            conn,
            null,
            """
            INSERT INTO GuiPresenceHint (Id, SessionId, ProcessId, UpdatedAtUtc)
            VALUES (1, $sid, $pid, $now)
            ON CONFLICT(Id) DO UPDATE SET
                SessionId = excluded.SessionId,
                ProcessId = excluded.ProcessId,
                UpdatedAtUtc = excluded.UpdatedAtUtc;
            """,
            cancellationToken,
            ("$sid", string.IsNullOrWhiteSpace(sessionId) ? null : sessionId.Trim()),
            ("$pid", processId),
            ("$now", DateTimeOffset.UtcNow.ToString("O")));
    }

    public async Task<GuiPresenceHint?> GetGuiPresenceHintAsync(CancellationToken cancellationToken = default)
    {
        await appRegistry.EnsureInitializedAsync(cancellationToken);
        await using var conn = await appRegistry.OpenConfiguredAppConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT SessionId, ProcessId, UpdatedAtUtc FROM GuiPresenceHint WHERE Id = 1;";
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await r.ReadAsync(cancellationToken))
            return null;

        var sessionId = r.IsDBNull(0) ? null : r.GetString(0);
        int? processId = r.IsDBNull(1) ? null : r.GetInt32(1);
        var updatedAt = ParseTimestamp(r.GetString(2));
        return new GuiPresenceHint(sessionId, processId, updatedAt);
    }

    public async Task<string?> GetLiveGuiActiveSessionIdAsync(CancellationToken cancellationToken = default)
    {
        var hint = await GetGuiPresenceHintAsync(cancellationToken);
        if (hint is null || string.IsNullOrWhiteSpace(hint.SessionId))
            return null;

        if (hint.ProcessId.HasValue && !IsProcessAlive(hint.ProcessId.Value))
            return null;

        return hint.SessionId;
    }

    public static WorkspaceListItem ToListItem(WorkspaceCatalogRow row, string? liveGuiSessionId)
    {
        string status = row.Status;
        string? lastError = row.LastError;

        if (string.Equals(status, "Published", StringComparison.OrdinalIgnoreCase) && !File.Exists(row.DbPath))
        {
            status = "Damaged";
            lastError ??= $"Session metadata file is missing: '{row.DbPath}'.";
        }

        return new WorkspaceListItem(
            Id: row.WorkspaceId,
            Kind: "session",
            SubType: "session",
            StorageDirectory: row.StorageDirectory,
            ItemCount: row.ItemCount,
            Title: row.Title,
            Description: row.Description,
            Status: status,
            LastError: lastError,
            ArticleCount: row.ArticleCount,
            QuestionCount: row.QuestionCount,
            CreatedAtUtc: row.CreatedAtUtc,
            UpdatedAtUtc: row.UpdatedAtUtc,
            IsActiveInGui: !string.IsNullOrWhiteSpace(liveGuiSessionId) &&
                           string.Equals(row.WorkspaceId, liveGuiSessionId, StringComparison.Ordinal));
    }

    private static bool IsProcessAlive(int pid)
    {
        if (pid <= 0)
            return false;
        try
        {
            using var proc = Process.GetProcessById(pid);
            return !proc.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static WorkspaceCatalogRow ReadRow(SqliteDataReader r) => new(
        WorkspaceId: r.GetString(0),
        Title: r.IsDBNull(1) ? null : r.GetString(1),
        Description: r.IsDBNull(2) ? null : r.GetString(2),
        Status: r.IsDBNull(3) ? "Published" : r.GetString(3),
        LastError: r.IsDBNull(4) ? null : r.GetString(4),
        DbPath: r.GetString(5),
        StorageDirectory: r.GetString(6),
        CreatedAtUtc: ParseTimestamp(r.GetString(7)),
        UpdatedAtUtc: ParseTimestamp(r.GetString(8)),
        ArticleCount: r.IsDBNull(9) ? 0 : r.GetInt32(9),
        QuestionCount: r.IsDBNull(10) ? 0 : r.GetInt32(10),
        ItemCount: r.IsDBNull(11) ? 0 : r.GetInt32(11),
        DbLastWriteUtc: r.IsDBNull(12) ? null : r.GetString(12));

    private static DateTimeOffset ParseTimestamp(string raw) =>
        DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto)
            ? dto
            : DateTimeOffset.UtcNow;

    private static async Task ExecAsync(
        SqliteConnection conn,
        SqliteTransaction? tx,
        string sql,
        CancellationToken ct,
        params (string Name, object? Value)[] parameters)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (name, val) in parameters)
            cmd.Parameters.AddWithValue(name, val ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
