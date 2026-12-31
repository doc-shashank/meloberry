using System.Text.Json;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Workspaces;
using Microsoft.Data.Sqlite;

namespace Meloberry.Infrastructure.Workspaces;

public sealed class WorkspaceSessionDbStore
{
    public Task SaveSessionAsync(StudySession session, CancellationToken cancellationToken = default) =>
        SaveSessionDocumentAsync(session, pendingSpecs: [], studioMeta: null, cancellationToken);

    public async Task SaveSessionDocumentAsync(
        StudySession session,
        IReadOnlyList<PendingSpecItem> pendingSpecs,
        SessionStudioMetadata? studioMeta = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(pendingSpecs);

        Directory.CreateDirectory(session.WorkingDirectory);
        Directory.CreateDirectory(Path.Combine(session.WorkingDirectory, "assets"));
        var dbPath = Path.Combine(session.WorkingDirectory, $"{session.Id}.db");

        await using var conn = await OpenConfiguredConnectionAsync(dbPath, cancellationToken);
        await ExecAsync(conn, null, "PRAGMA synchronous = NORMAL;", cancellationToken);
        await EnsureSchemaAsync(conn, cancellationToken);

        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(cancellationToken);
        await ExecAsync(conn, tx, "DELETE FROM PendingSpecs; DELETE FROM Questions; DELETE FROM ArticleBlocks; DELETE FROM Components; DELETE FROM WorkspaceMeta;", cancellationToken);
        await ExecAsync(
            conn,
            tx,
            "INSERT INTO WorkspaceMeta (Id, Kind, SubType, ActiveComponentId, Name, Description, Subject, Topic, SourceText, UsePdfExtraction, WorkflowMode) VALUES ($id, 'session', 'session', $act, $n, $d, $sub, $top, $src, $pdf, $mode);",
            cancellationToken,
            ("$id", session.Id),
            ("$act", session.ActiveComponentId),
            ("$n", session.Name),
            ("$d", session.Description),
            ("$sub", session.Subject ?? string.Empty),
            ("$top", session.Topic ?? string.Empty),
            ("$src", studioMeta?.SourceText),
            ("$pdf", studioMeta?.UsePdfExtraction == true ? 1 : 0),
            ("$mode", (studioMeta?.WorkflowMode ?? SessionWorkflowMode.Direct).ToString()));

        await using var compCmd = PrepareInsertComponentCommand(conn, tx);
        await using var blockCmd = PrepareInsertArticleBlockCommand(conn, tx);
        await using var qCmd = PrepareInsertQuestionCommand(conn, tx);
        await using var pendingCmd = PrepareInsertPendingSpecCommand(conn, tx);

        foreach (var comp in session.Components)
        {
            await ExecuteInsertComponentAsync(compCmd, comp, cancellationToken);

            if (comp.SupportsArticleBlocks)
            {
                foreach (var block in comp.ArticleBlocks)
                    await ExecuteInsertArticleBlockAsync(blockCmd, block, cancellationToken);
            }
            if (comp.SupportsQuestions && comp.Quiz is not null)
            {
                foreach (var question in comp.Quiz.Questions)
                    await ExecuteInsertQuestionAsync(qCmd, question, cancellationToken);
            }
        }

        foreach (var pending in pendingSpecs)
            await ExecuteInsertPendingSpecAsync(pendingCmd, pending, cancellationToken);

        await tx.CommitAsync(cancellationToken);
    }

    public async Task UpdateSessionMetadataAsync(
        string dbPath,
        string sessionId,
        string? name,
        string? description,
        bool hasDescription = true,
        string? subject = null,
        string? topic = null,
        CancellationToken cancellationToken = default)
    {
        await using var conn = await OpenConfiguredConnectionAsync(dbPath, cancellationToken);
        await EnsureColumnExistsAsync(conn, "WorkspaceMeta", "Subject", "TEXT NOT NULL DEFAULT ''", cancellationToken);
        await EnsureColumnExistsAsync(conn, "WorkspaceMeta", "Topic", "TEXT NOT NULL DEFAULT ''", cancellationToken);
        await ExecAsync(conn, null, "PRAGMA synchronous = NORMAL;", cancellationToken);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(cancellationToken);
        await ExecAsync(
            conn,
            tx,
            """
            UPDATE WorkspaceMeta
            SET Name = COALESCE($n, Name),
                Description = CASE WHEN $hasDesc = 1 THEN $d ELSE Description END,
                Subject = COALESCE($sub, Subject),
                Topic = COALESCE($top, Topic)
            WHERE Id = $id;
            """,
            cancellationToken,
            ("$id", sessionId),
            ("$n", name),
            ("$hasDesc", hasDescription ? 1 : 0),
            ("$d", description),
            ("$sub", subject),
            ("$top", topic));
        await tx.CommitAsync(cancellationToken);
    }

    public async Task<StudySession?> LoadSessionAsync(
        string dbPath,
        string storageDirectory,
        CancellationToken cancellationToken = default)
    {
        var loaded = await LoadSessionWithPendingAsync(dbPath, storageDirectory, cancellationToken);
        return loaded?.Session;
    }

    public async Task<(StudySession Session, IReadOnlyList<PendingSpecItem> PendingSpecs, SessionStudioMetadata StudioMeta)?> LoadSessionWithPendingAsync(
        string dbPath,
        string storageDirectory,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(dbPath))
            return null;

        await using var conn = await OpenConfiguredConnectionAsync(dbPath, cancellationToken);
        await EnsureSchemaAsync(conn, cancellationToken);

        string sessionId;
        string? activeId;
        string? name;
        string? desc;
        string subject;
        string topic;
        string? sourceText;
        bool usePdfExtraction;
        SessionWorkflowMode workflowMode = SessionWorkflowMode.Direct;
        await using (var metaCmd = conn.CreateCommand())
        {
            metaCmd.CommandText = "SELECT Id, ActiveComponentId, Name, Description, Subject, Topic, SourceText, UsePdfExtraction, WorkflowMode FROM WorkspaceMeta LIMIT 1;";
            await using var r = await metaCmd.ExecuteReaderAsync(cancellationToken);
            if (!await r.ReadAsync(cancellationToken))
                return null;

            sessionId = r.GetString(0);
            activeId = r.IsDBNull(1) ? null : r.GetString(1);
            name = r.IsDBNull(2) ? null : r.GetString(2);
            desc = r.IsDBNull(3) ? null : r.GetString(3);
            subject = r.IsDBNull(4) ? string.Empty : r.GetString(4);
            topic = r.IsDBNull(5) ? string.Empty : r.GetString(5);
            sourceText = r.IsDBNull(6) ? null : r.GetString(6);
            usePdfExtraction = !r.IsDBNull(7) && r.GetInt32(7) != 0;
            if (!r.IsDBNull(8) && Enum.TryParse<SessionWorkflowMode>(r.GetString(8), true, out var parsedMode))
                workflowMode = parsedMode;
        }

        var blocksByComp = await LoadArticleBlocksAsync(conn, cancellationToken);
        var questionsByContainer = await LoadQuestionsAsync(conn, cancellationToken);
        var pendingSpecs = await LoadPendingSpecsCoreAsync(conn, cancellationToken);
        var components = new List<SessionComponent>();

        await using (var compCmd = conn.CreateCommand())
        {
            compCmd.CommandText = "SELECT Id, SortIndex, Kind, QuizType, LayoutOverridesJson, Title, RefKey, LinksJson FROM Components ORDER BY SortIndex;";
            await using var r = await compCmd.ExecuteReaderAsync(cancellationToken);
            while (await r.ReadAsync(cancellationToken))
            {
                var cid = r.GetString(0);
                var idx = Math.Max(1, r.GetInt32(1));
                var rawKind = r.GetString(2);
                if (!Enum.TryParse<ComponentKind>(rawKind, true, out var kind) || !Enum.IsDefined(kind))
                    throw new InvalidDataException($"Unsupported persisted component kind '{rawKind}' on component '{cid}'.");

                var qt = r.IsDBNull(3) ? null : r.GetString(3);
                var ov = DeserializeOverrides(r.IsDBNull(4) ? null : r.GetString(4));
                var title = r.IsDBNull(5) ? null : r.GetString(5);
                var refKey = r.IsDBNull(6) ? null : r.GetString(6);
                var rawLinks = r.IsDBNull(7) ? null : r.GetString(7);
                List<ArticleLinkCard>? linkCards = null;
                if (!string.IsNullOrWhiteSpace(rawLinks) && PayloadCodec.TryDeserialize<List<ArticleLinkCard>>(rawLinks, out var parsedLinks))
                    linkCards = parsedLinks;

                Quiz? quiz = null;
                if (kind is ComponentKind.Quiz or ComponentKind.CaseStudy)
                {
                    if (qt is not null)
                    {
                        if (!Enum.TryParse<QuizType>(qt, true, out var parsedQt) || !Enum.IsDefined(parsedQt))
                            throw new InvalidDataException($"Unsupported persisted quizType '{qt}' on component '{cid}'.");
                        quiz = Quiz.Rehydrate(cid, parsedQt, storageDirectory, questionsByContainer.TryGetValue(cid, out var ql) ? ql : []);
                    }
                    else
                    {
                        quiz = Quiz.Rehydrate(cid, QuizType.Mixed, storageDirectory, questionsByContainer.TryGetValue(cid, out var ql) ? ql : []);
                    }
                }

                components.Add(SessionComponent.Rehydrate(
                    cid,
                    sessionId,
                    idx,
                    kind,
                    quiz,
                    blocksByComp.TryGetValue(cid, out var bl) ? bl : [],
                    ov,
                    title,
                    refKey,
                    linkCards));
            }
        }

        var session = StudySession.Rehydrate(sessionId, storageDirectory, activeId, components, name, desc, subject, topic);
        var studioMeta = new SessionStudioMetadata(sourceText, usePdfExtraction, workflowMode);
        return (session, pendingSpecs, studioMeta);
    }

    public async Task<IReadOnlyList<PendingSpecItem>> LoadPendingSpecsAsync(
        string dbPath,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(dbPath))
            return [];

        await using var conn = await OpenConfiguredConnectionAsync(dbPath, cancellationToken);
        await EnsureSchemaAsync(conn, cancellationToken);
        return await LoadPendingSpecsCoreAsync(conn, cancellationToken);
    }

    private static async Task<SqliteConnection> OpenConfiguredConnectionAsync(string dbPath, CancellationToken ct)
    {
        var conn = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        try
        {
            await conn.OpenAsync(ct);
            await ExecAsync(conn, null, "PRAGMA busy_timeout = 5000;", ct);
            await ExecAsync(conn, null, "PRAGMA journal_mode = WAL;", ct);
            return conn;
        }
        catch
        {
            await conn.DisposeAsync();
            throw;
        }
    }

    private static async Task EnsureSchemaAsync(SqliteConnection conn, CancellationToken ct)
    {
        await ExecAsync(conn, null, """
            CREATE TABLE IF NOT EXISTS WorkspaceMeta (Id TEXT PRIMARY KEY, Kind TEXT NOT NULL, SubType TEXT NOT NULL, ActiveComponentId TEXT NULL, Name TEXT NULL, Description TEXT NULL, Subject TEXT NOT NULL DEFAULT '', Topic TEXT NOT NULL DEFAULT '', SourceText TEXT NULL, UsePdfExtraction INTEGER NOT NULL DEFAULT 0, WorkflowMode TEXT NOT NULL DEFAULT 'Direct');
            CREATE TABLE IF NOT EXISTS Components (Id TEXT PRIMARY KEY, SortIndex INTEGER NOT NULL, Kind TEXT NOT NULL, QuizType TEXT NULL, LayoutOverridesJson TEXT NULL, Title TEXT NULL, RefKey TEXT NULL, LinksJson TEXT NULL);
            CREATE TABLE IF NOT EXISTS ArticleBlocks (Id TEXT PRIMARY KEY, ComponentId TEXT NOT NULL, SortIndex INTEGER NOT NULL, BlockKind TEXT NOT NULL, TextContent TEXT NULL, ImagePath TEXT NULL, RefKey TEXT NULL, Caption TEXT NULL, Alt TEXT NULL, CalloutTone TEXT NULL, Title TEXT NULL, PayloadJson TEXT NULL, SourceCitationJson TEXT NULL, StageIndex INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE IF NOT EXISTS Questions (Id TEXT PRIMARY KEY, ContainerId TEXT NOT NULL, SortIndex INTEGER NOT NULL, QuestionType TEXT NOT NULL, LayoutOverridesJson TEXT NULL, RefKey TEXT NULL, PayloadJson TEXT NOT NULL, SourceCitationJson TEXT NULL, StageIndex INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE IF NOT EXISTS PendingSpecs (Id TEXT PRIMARY KEY, ComponentId TEXT NOT NULL, SortIndex INTEGER NOT NULL, Topic TEXT NOT NULL, Subtype TEXT NULL, ContentMode TEXT NOT NULL, RawDataJson TEXT NULL, BodyFile TEXT NULL, Notes TEXT NULL, RefKey TEXT NULL, StageIndex INTEGER NOT NULL DEFAULT 0, ValidationErrorCode TEXT NULL, ValidationError TEXT NULL);
            """, ct);
        await EnsureColumnExistsAsync(conn, "WorkspaceMeta", "Subject", "TEXT NOT NULL DEFAULT ''", ct);
        await EnsureColumnExistsAsync(conn, "WorkspaceMeta", "Topic", "TEXT NOT NULL DEFAULT ''", ct);
        await EnsureColumnExistsAsync(conn, "WorkspaceMeta", "SourceText", "TEXT NULL", ct);
        await EnsureColumnExistsAsync(conn, "WorkspaceMeta", "UsePdfExtraction", "INTEGER NOT NULL DEFAULT 0", ct);
        await EnsureColumnExistsAsync(conn, "WorkspaceMeta", "WorkflowMode", "TEXT NOT NULL DEFAULT 'Direct'", ct);
        await EnsureColumnExistsAsync(conn, "ArticleBlocks", "SourceCitationJson", "TEXT NULL", ct);
        await EnsureColumnExistsAsync(conn, "ArticleBlocks", "StageIndex", "INTEGER NOT NULL DEFAULT 0", ct);
        await EnsureColumnExistsAsync(conn, "Questions", "SourceCitationJson", "TEXT NULL", ct);
        await EnsureColumnExistsAsync(conn, "Questions", "StageIndex", "INTEGER NOT NULL DEFAULT 0", ct);
    }

    private static async Task EnsureColumnExistsAsync(
        SqliteConnection conn,
        string tableName,
        string columnName,
        string columnDefinition,
        CancellationToken ct)
    {
        await using var checkCmd = conn.CreateCommand();
        checkCmd.CommandText = $"PRAGMA table_info({tableName});";
        await using var reader = await checkCmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            if (string.Equals(reader.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
                return;
        }
        await reader.CloseAsync();
        await ExecAsync(conn, null, $"ALTER TABLE {tableName} ADD COLUMN {columnName} {columnDefinition};", ct);
    }

    private static SqliteCommand PrepareInsertComponentCommand(SqliteConnection conn, SqliteTransaction tx)
    {
        var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT INTO Components (Id, SortIndex, Kind, QuizType, LayoutOverridesJson, Title, RefKey, LinksJson) VALUES ($id, $idx, $kind, $qt, $lj, $title, $ref, $links);";
        cmd.Parameters.Add("$id", SqliteType.Text);
        cmd.Parameters.Add("$idx", SqliteType.Integer);
        cmd.Parameters.Add("$kind", SqliteType.Text);
        cmd.Parameters.Add("$qt", SqliteType.Text);
        cmd.Parameters.Add("$lj", SqliteType.Text);
        cmd.Parameters.Add("$title", SqliteType.Text);
        cmd.Parameters.Add("$ref", SqliteType.Text);
        cmd.Parameters.Add("$links", SqliteType.Text);
        return cmd;
    }

    private static Task ExecuteInsertComponentAsync(SqliteCommand cmd, SessionComponent comp, CancellationToken ct)
    {
        var linksJson = comp.LinkCards.Count > 0 ? PayloadCodec.Serialize(comp.LinkCards) : null;
        cmd.Parameters["$id"].Value = comp.Id;
        cmd.Parameters["$idx"].Value = comp.Index;
        cmd.Parameters["$kind"].Value = comp.Kind.ToString();
        cmd.Parameters["$qt"].Value = (object?)comp.Quiz?.Type.ToString() ?? DBNull.Value;
        cmd.Parameters["$lj"].Value = JsonSerializer.Serialize(comp.LayoutOverrides);
        cmd.Parameters["$title"].Value = (object?)comp.Title ?? DBNull.Value;
        cmd.Parameters["$ref"].Value = (object?)comp.RefKey ?? DBNull.Value;
        cmd.Parameters["$links"].Value = (object?)linksJson ?? DBNull.Value;
        return cmd.ExecuteNonQueryAsync(ct);
    }

    private static SqliteCommand PrepareInsertArticleBlockCommand(SqliteConnection conn, SqliteTransaction tx)
    {
        var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT INTO ArticleBlocks (Id, ComponentId, SortIndex, BlockKind, TextContent, ImagePath, RefKey, Caption, Alt, CalloutTone, Title, PayloadJson, SourceCitationJson, StageIndex) VALUES ($id, $cid, $idx, $kind, $txt, $img, $ref, $cap, $alt, $tone, $title, $pj, $cite, $stage);";
        cmd.Parameters.Add("$id", SqliteType.Text);
        cmd.Parameters.Add("$cid", SqliteType.Text);
        cmd.Parameters.Add("$idx", SqliteType.Integer);
        cmd.Parameters.Add("$kind", SqliteType.Text);
        cmd.Parameters.Add("$txt", SqliteType.Text);
        cmd.Parameters.Add("$img", SqliteType.Text);
        cmd.Parameters.Add("$ref", SqliteType.Text);
        cmd.Parameters.Add("$cap", SqliteType.Text);
        cmd.Parameters.Add("$alt", SqliteType.Text);
        cmd.Parameters.Add("$tone", SqliteType.Text);
        cmd.Parameters.Add("$title", SqliteType.Text);
        cmd.Parameters.Add("$pj", SqliteType.Text);
        cmd.Parameters.Add("$cite", SqliteType.Text);
        cmd.Parameters.Add("$stage", SqliteType.Integer);
        return cmd;
    }

    private static Task ExecuteInsertArticleBlockAsync(SqliteCommand cmd, ArticleBlock b, CancellationToken ct)
    {
        string? toneStr = b.CalloutTone.HasValue ? ArticleBlock.CalloutToneToString(b.CalloutTone.Value) : null;
        string? citeJson = b.SourceCitation is not null ? PayloadCodec.Serialize(b.SourceCitation) : null;
        cmd.Parameters["$id"].Value = b.Id;
        cmd.Parameters["$cid"].Value = b.ComponentId;
        cmd.Parameters["$idx"].Value = b.Index;
        cmd.Parameters["$kind"].Value = b.Kind.ToString();
        cmd.Parameters["$txt"].Value = (object?)b.TextContent ?? DBNull.Value;
        cmd.Parameters["$img"].Value = (object?)b.ImagePath ?? DBNull.Value;
        cmd.Parameters["$ref"].Value = (object?)b.RefKey ?? DBNull.Value;
        cmd.Parameters["$cap"].Value = (object?)b.Caption ?? DBNull.Value;
        cmd.Parameters["$alt"].Value = (object?)b.Alt ?? DBNull.Value;
        cmd.Parameters["$tone"].Value = (object?)toneStr ?? DBNull.Value;
        cmd.Parameters["$title"].Value = (object?)b.Title ?? DBNull.Value;
        cmd.Parameters["$pj"].Value = (object?)b.PayloadJson ?? DBNull.Value;
        cmd.Parameters["$cite"].Value = (object?)citeJson ?? DBNull.Value;
        cmd.Parameters["$stage"].Value = b.StageIndex;
        return cmd.ExecuteNonQueryAsync(ct);
    }

    private static SqliteCommand PrepareInsertQuestionCommand(SqliteConnection conn, SqliteTransaction tx)
    {
        var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO Questions (Id, ContainerId, SortIndex, QuestionType, LayoutOverridesJson, RefKey, PayloadJson, SourceCitationJson, StageIndex)
            VALUES ($id, $cid, $idx, $qt, $lj, $ref, $pj, $cite, $stage);
            """;
        cmd.Parameters.Add("$id", SqliteType.Text);
        cmd.Parameters.Add("$cid", SqliteType.Text);
        cmd.Parameters.Add("$idx", SqliteType.Integer);
        cmd.Parameters.Add("$qt", SqliteType.Text);
        cmd.Parameters.Add("$lj", SqliteType.Text);
        cmd.Parameters.Add("$ref", SqliteType.Text);
        cmd.Parameters.Add("$pj", SqliteType.Text);
        cmd.Parameters.Add("$cite", SqliteType.Text);
        cmd.Parameters.Add("$stage", SqliteType.Integer);
        return cmd;
    }

    private static Task ExecuteInsertQuestionAsync(SqliteCommand qCmd, Question question, CancellationToken ct)
    {
        string? citeJson = question.SourceCitation is not null ? PayloadCodec.Serialize(question.SourceCitation) : null;
        qCmd.Parameters["$id"].Value = question.Id;
        qCmd.Parameters["$cid"].Value = question.ContainerId;
        qCmd.Parameters["$idx"].Value = question.Index;
        qCmd.Parameters["$qt"].Value = question.Type.ToString();
        qCmd.Parameters["$lj"].Value = JsonSerializer.Serialize(question.LayoutOverrides);
        qCmd.Parameters["$ref"].Value = (object?)question.RefKey ?? DBNull.Value;
        qCmd.Parameters["$pj"].Value = SerializeQuestionPayload(question);
        qCmd.Parameters["$cite"].Value = (object?)citeJson ?? DBNull.Value;
        qCmd.Parameters["$stage"].Value = question.StageIndex;
        return qCmd.ExecuteNonQueryAsync(ct);
    }

    private static SqliteCommand PrepareInsertPendingSpecCommand(SqliteConnection conn, SqliteTransaction tx)
    {
        var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO PendingSpecs (Id, ComponentId, SortIndex, Topic, Subtype, ContentMode, RawDataJson, BodyFile, Notes, RefKey, StageIndex, ValidationErrorCode, ValidationError)
            VALUES ($id, $cid, $idx, $topic, $sub, $mode, $raw, $bf, $notes, $ref, $stage, $errCode, $err);
            """;
        cmd.Parameters.Add("$id", SqliteType.Text);
        cmd.Parameters.Add("$cid", SqliteType.Text);
        cmd.Parameters.Add("$idx", SqliteType.Integer);
        cmd.Parameters.Add("$topic", SqliteType.Text);
        cmd.Parameters.Add("$sub", SqliteType.Text);
        cmd.Parameters.Add("$mode", SqliteType.Text);
        cmd.Parameters.Add("$raw", SqliteType.Text);
        cmd.Parameters.Add("$bf", SqliteType.Text);
        cmd.Parameters.Add("$notes", SqliteType.Text);
        cmd.Parameters.Add("$ref", SqliteType.Text);
        cmd.Parameters.Add("$stage", SqliteType.Integer);
        cmd.Parameters.Add("$errCode", SqliteType.Text);
        cmd.Parameters.Add("$err", SqliteType.Text);
        return cmd;
    }

    private static Task ExecuteInsertPendingSpecAsync(SqliteCommand cmd, PendingSpecItem p, CancellationToken ct)
    {
        cmd.Parameters["$id"].Value = p.Id;
        cmd.Parameters["$cid"].Value = p.ComponentId;
        cmd.Parameters["$idx"].Value = p.SortIndex;
        cmd.Parameters["$topic"].Value = p.Topic;
        cmd.Parameters["$sub"].Value = (object?)p.Subtype ?? DBNull.Value;
        cmd.Parameters["$mode"].Value = p.ContentMode.ToString();
        cmd.Parameters["$raw"].Value = (object?)p.RawDataJson ?? DBNull.Value;
        cmd.Parameters["$bf"].Value = (object?)p.BodyFile ?? DBNull.Value;
        cmd.Parameters["$notes"].Value = (object?)p.Notes ?? DBNull.Value;
        cmd.Parameters["$ref"].Value = (object?)p.RefKey ?? DBNull.Value;
        cmd.Parameters["$stage"].Value = p.StageIndex;
        cmd.Parameters["$errCode"].Value = (object?)p.ValidationErrorCode ?? DBNull.Value;
        cmd.Parameters["$err"].Value = (object?)p.ValidationError ?? DBNull.Value;
        return cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task<IReadOnlyList<PendingSpecItem>> LoadPendingSpecsCoreAsync(SqliteConnection conn, CancellationToken ct)
    {
        var list = new List<PendingSpecItem>();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Id, ComponentId, SortIndex, Topic, Subtype, ContentMode, RawDataJson, BodyFile, Notes, RefKey, StageIndex, ValidationErrorCode, ValidationError FROM PendingSpecs ORDER BY SortIndex, Id;";
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var rawMode = r.IsDBNull(5) ? "None" : r.GetString(5);
            if (!Enum.TryParse<SpecContentMode>(rawMode, true, out var mode))
                mode = SpecContentMode.None;

            list.Add(PendingSpecItem.Rehydrate(
                id: r.GetString(0),
                componentId: r.GetString(1),
                sortIndex: Math.Max(1, r.GetInt32(2)),
                topic: r.GetString(3),
                subtype: r.IsDBNull(4) ? null : r.GetString(4),
                contentMode: mode,
                rawDataJson: r.IsDBNull(6) ? null : r.GetString(6),
                bodyFile: r.IsDBNull(7) ? null : r.GetString(7),
                notes: r.IsDBNull(8) ? null : r.GetString(8),
                refKey: r.IsDBNull(9) ? null : r.GetString(9),
                stageIndex: r.IsDBNull(10) ? 0 : Math.Max(0, r.GetInt32(10)),
                validationErrorCode: r.IsDBNull(11) ? null : r.GetString(11),
                validationError: r.IsDBNull(12) ? null : r.GetString(12)));
        }
        return list;
    }

    private static string SerializeQuestionPayload(Question question) => question switch
    {
        McqQuestion m => PayloadCodec.Serialize(new PersistedMcqPayload(
            m.Text,
            m.MaxOptions,
            m.IsMultiCorrect,
            m.ImagePath,
            m.Explanation,
            m.Options.Select(o => new PersistedMcqOption(o.Index, o.Text, o.ImagePath, o.IsCorrect, o.Explanation)).ToList(),
            m.ShuffleOptions)),
        FlashcardQuestion f => PayloadCodec.Serialize(new PersistedFlashcardPayload(
            new PersistedFlashcardSide(f.Front.Text, f.Front.ImagePath, f.Front.Position, f.Front.IsPositionExplicit),
            new PersistedFlashcardSide(f.Back.Text, f.Back.ImagePath, f.Back.Position, f.Back.IsPositionExplicit))),
        PayloadQuestion p => p.PayloadJson ?? "{}",
        _ => throw new InvalidOperationException($"Unsupported question type '{question.GetType().Name}'.")
    };

    private static async Task<Dictionary<string, List<ArticleBlock>>> LoadArticleBlocksAsync(SqliteConnection conn, CancellationToken ct)
    {
        var map = new Dictionary<string, List<ArticleBlock>>(StringComparer.Ordinal);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Id, ComponentId, SortIndex, BlockKind, TextContent, ImagePath, RefKey, Caption, Alt, CalloutTone, Title, PayloadJson, SourceCitationJson, StageIndex FROM ArticleBlocks ORDER BY SortIndex;";
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var compId = r.GetString(1);
            var rawBlockKind = r.GetString(3);
            if (!Enum.TryParse<ArticleBlockKind>(rawBlockKind, true, out var kind) || !Enum.IsDefined(kind))
                throw new InvalidDataException($"Unsupported persisted article block kind '{rawBlockKind}' on block '{r.GetString(0)}'.");

            CalloutTone? calloutTone = null;
            if (kind == ArticleBlockKind.Callout)
            {
                var rawTone = r.IsDBNull(9) ? null : r.GetString(9);
                if (!ArticleBlock.TryParseCalloutTone(rawTone, out var parsedTone))
                    throw new InvalidDataException($"Invalid or missing persisted calloutTone '{rawTone}' on callout block '{r.GetString(0)}'.");
                calloutTone = parsedTone;
            }
            else if (!r.IsDBNull(9))
            {
                var rawTone = r.GetString(9);
                if (!ArticleBlock.TryParseCalloutTone(rawTone, out var parsedTone))
                    throw new InvalidDataException($"Unsupported persisted calloutTone '{rawTone}' on block '{r.GetString(0)}'.");
                calloutTone = parsedTone;
            }

            SourceCitation? citation = null;
            if (!r.IsDBNull(12))
            {
                var rawCite = r.GetString(12);
                if (PayloadCodec.TryDeserialize<SourceCitation>(rawCite, out var parsedCite))
                    citation = parsedCite;
            }

            var stageIndex = r.FieldCount > 13 && !r.IsDBNull(13) ? Math.Max(0, r.GetInt32(13)) : 0;
            var block = ArticleBlock.Rehydrate(
                r.GetString(0),
                compId,
                Math.Max(1, r.GetInt32(2)),
                kind,
                r.IsDBNull(4) ? null : r.GetString(4),
                r.IsDBNull(5) ? null : r.GetString(5),
                r.IsDBNull(6) ? null : r.GetString(6),
                r.IsDBNull(7) ? null : r.GetString(7),
                r.IsDBNull(8) ? null : r.GetString(8),
                calloutTone,
                r.IsDBNull(10) ? null : r.GetString(10),
                r.IsDBNull(11) ? null : r.GetString(11),
                citation,
                stageIndex);

            (map.TryGetValue(compId, out var list) ? list : map[compId] = []).Add(block);
        }

        return map;
    }

    private static async Task<Dictionary<string, List<Question>>> LoadQuestionsAsync(SqliteConnection conn, CancellationToken ct)
    {
        var map = new Dictionary<string, List<Question>>(StringComparer.Ordinal);
        await using var qCmd = conn.CreateCommand();
        qCmd.CommandText = "SELECT Id, ContainerId, SortIndex, QuestionType, LayoutOverridesJson, RefKey, PayloadJson, SourceCitationJson, StageIndex FROM Questions ORDER BY SortIndex;";
        await using var r = await qCmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var qid = r.GetString(0);
            var cid = r.GetString(1);
            var idx = Math.Max(1, r.GetInt32(2));
            var rawQType = r.GetString(3);
            if (!Enum.TryParse<QuestionType>(rawQType, true, out var qType) || !Enum.IsDefined(qType))
                throw new InvalidDataException($"Unsupported persisted questionType '{rawQType}' on question '{qid}'.");

            var ov = DeserializeOverrides(r.IsDBNull(4) ? null : r.GetString(4));
            var refKey = r.IsDBNull(5) ? null : r.GetString(5);
            var payloadJson = r.IsDBNull(6) ? "{}" : r.GetString(6);
            SourceCitation? citation = null;
            if (!r.IsDBNull(7))
            {
                var rawCite = r.GetString(7);
                if (PayloadCodec.TryDeserialize<SourceCitation>(rawCite, out var parsedCite))
                    citation = parsedCite;
            }

            Question q = qType switch
            {
                QuestionType.Mcq => RehydrateMcqRow(qid, cid, idx, payloadJson, ov, refKey),
                QuestionType.Flashcard => RehydrateFlashcardRow(qid, cid, idx, payloadJson, ov, refKey),
                _ when DomainContentSpecRegistry.TryGetByQuestionType(qType, out _) =>
                    PayloadQuestion.Rehydrate(qid, cid, idx, qType, payloadJson, ov, refKey),
                _ => throw new InvalidDataException($"Unsupported persisted question type '{qType}'.")
            };
            if (citation is not null)
                q.SetSourceCitation(citation);
            if (r.FieldCount > 8 && !r.IsDBNull(8))
                q.SetStageIndex(r.GetInt32(8));

            (map.TryGetValue(cid, out var qList) ? qList : map[cid] = []).Add(q);
        }

        return map;
    }

    private static McqQuestion RehydrateMcqRow(
        string qid,
        string cid,
        int idx,
        string payloadJson,
        Dictionary<string, string>? ov,
        string? refKey)
    {
        if (!PayloadCodec.TryDeserialize<PersistedMcqPayload>(payloadJson, out var p) || p is null)
            throw new InvalidDataException($"Malformed persisted MCQ payload on question '{qid}'.");
        var opts = (p.Options ?? [])
            .Select(o => McqOption.Create(o.Index, o.Text, o.ImagePath, o.IsCorrect, o.Explanation))
            .ToList();
        return McqQuestion.Rehydrate(qid, cid, idx, p.Text ?? string.Empty, p.MaxOptions, p.IsMultiCorrect, opts, ov, p.ImagePath, p.Explanation, refKey, p.ShuffleOptions);
    }

    private static FlashcardQuestion RehydrateFlashcardRow(
        string qid,
        string cid,
        int idx,
        string payloadJson,
        Dictionary<string, string>? ov,
        string? refKey)
    {
        if (!PayloadCodec.TryDeserialize<PersistedFlashcardPayload>(payloadJson, out var p) || p is null)
            throw new InvalidDataException($"Malformed persisted Flashcard payload on question '{qid}'.");
        return FlashcardQuestion.Rehydrate(
            qid,
            cid,
            idx,
            FlashcardSide.Rehydrate(p.Front.Text, p.Front.ImagePath, p.Front.Position, p.Front.IsPositionExplicit),
            FlashcardSide.Rehydrate(p.Back.Text, p.Back.ImagePath, p.Back.Position, p.Back.IsPositionExplicit),
            ov,
            refKey);
    }

    private static Dictionary<string, string>? DeserializeOverrides(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
        return parsed is null ? null : new Dictionary<string, string>(parsed, StringComparer.OrdinalIgnoreCase);
    }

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

    private sealed record PersistedMcqOption(int Index, string? Text, string? ImagePath, bool IsCorrect, string? Explanation = null);
    private sealed record PersistedMcqPayload(string? Text, int MaxOptions, bool IsMultiCorrect, string? ImagePath, string? Explanation, List<PersistedMcqOption>? Options, bool ShuffleOptions = false);
    private sealed record PersistedFlashcardSide(string? Text, string? ImagePath, MediaPosition Position, bool IsPositionExplicit);
    private sealed record PersistedFlashcardPayload(PersistedFlashcardSide Front, PersistedFlashcardSide Back);
}
