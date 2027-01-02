using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Meloberry.Application.Analytics;
using Meloberry.Application.Kernel;
using Meloberry.Domain.Analytics;
using Meloberry.Domain.Analytics.SpacedRepetition;
using Meloberry.Domain.Kernel;
using Meloberry.Infrastructure.Kernel;
using Microsoft.Data.Sqlite;

namespace Meloberry.Infrastructure.Analytics;

public sealed class SqliteReviewScheduleStore(MeloberryStorageOptions options) : IReviewScheduleStore
{
    public const int CurrentSchemaVersion = 5;

    private const string CardSelectColumns = """
        WorkspaceId, QuestionId, QuestionKind, IntervalDays, Multiplier, Reps, Lapses,
        LastReviewedAtUtc, NextDueAtUtc, LastOutcome, RefKey, ComponentId, TopicTitle, IsLeech,
        Subject, Topic, Phase, Stability, Difficulty, ElapsedDays, ScheduledDays, SchedulerId, SchedulerParamsJson
        """;

    private static readonly JsonSerializerOptions JsonOptions = MeloberryJsonOptions.CompactCamelCaseIgnoreNull;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private volatile bool _initialized;

    private string ReviewScheduleDbPath => Path.Combine(options.AppDataDirectory, "review_schedule.db");

    public async Task<bool> HasIngestedReportAsync(
        string reportWorkspaceId,
        string completedAtUtc,
        CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);
        await using var conn = await OpenConfiguredConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT 1 FROM IngestedReports
            WHERE WorkspaceId = $wsId AND CompletedAtUtc = $completedAtUtc
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$wsId", reportWorkspaceId);
        cmd.Parameters.AddWithValue("$completedAtUtc", completedAtUtc);
        var result = await cmd.ExecuteScalarAsync(cancellationToken);
        return result is not null && result != DBNull.Value;
    }

    public async Task<ReviewCardState?> GetCardAsync(
        string workspaceId,
        string questionId,
        CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);
        await using var conn = await OpenConfiguredConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT {CardSelectColumns}
            FROM ReviewCards
            WHERE WorkspaceId = $wsId AND QuestionId = $qId
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$wsId", workspaceId);
        cmd.Parameters.AddWithValue("$qId", questionId);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadCard(reader) : null;
    }

    public async Task<ReviewCardState?> GetCardByRefKeyAsync(
        string workspaceId,
        string refKey,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(workspaceId) || string.IsNullOrWhiteSpace(refKey))
            return null;

        await EnsureInitializedAsync(cancellationToken);
        await using var conn = await OpenConfiguredConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT {CardSelectColumns}
            FROM ReviewCards
            WHERE WorkspaceId = $wsId AND RefKey = $refKey
            ORDER BY LastReviewedAtUtc DESC, NextDueAtUtc ASC
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$wsId", workspaceId.Trim());
        cmd.Parameters.AddWithValue("$refKey", refKey.Trim().ToLowerInvariant());
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadCard(reader) : null;
    }

    public async Task<DueCardsPageResult> QueryDueCardsAsync(
        DateTimeOffset asOfUtc,
        int limit,
        string? workspaceIdFilter = null,
        string? questionKindFilter = null,
        bool leechesOnly = false,
        IReadOnlyList<string>? workspaceIdsFilter = null,
        CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);
        await using var conn = await OpenConfiguredConnectionAsync(cancellationToken);

        var wsFilter = string.IsNullOrWhiteSpace(workspaceIdFilter) ? null : workspaceIdFilter.Trim();
        IReadOnlyList<string>? wsListFilter = wsFilter is not null
            ? [wsFilter]
            : workspaceIdsFilter is not null
                ? workspaceIdsFilter.Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim()).Distinct(StringComparer.Ordinal).ToList()
                : null;

        var asOfIso = asOfUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

        int totalTracked = 0;
        int dueCount = 0;
        int leechCount = 0;
        DateTimeOffset? nextDueAtUtc = null;

        void AddBaseFilters(SqliteCommand cmd, List<string> clauses)
        {
            var wsClause = BuildWorkspaceWhereClause(cmd, wsListFilter, prefixWhere: false);
            if (!string.IsNullOrEmpty(wsClause))
                clauses.Add(wsClause);
            if (!string.IsNullOrWhiteSpace(questionKindFilter))
            {
                clauses.Add("QuestionKind = $qKind");
                cmd.Parameters.AddWithValue("$qKind", questionKindFilter.Trim().ToLowerInvariant());
            }
            if (leechesOnly)
            {
                clauses.Add("IsLeech = 1");
            }
        }

        await using (var summaryCmd = conn.CreateCommand())
        {
            var clauses = new List<string>();
            AddBaseFilters(summaryCmd, clauses);
            var baseWhere = clauses.Count > 0 ? $"WHERE {string.Join(" AND ", clauses)}" : string.Empty;
            summaryCmd.CommandText = $"""
                SELECT COUNT(*),
                       COALESCE(SUM(CASE WHEN NextDueAtUtc <= $asOfUtc THEN 1 ELSE 0 END), 0),
                       COALESCE(SUM(CASE WHEN IsLeech = 1 THEN 1 ELSE 0 END), 0),
                       MIN(NextDueAtUtc)
                FROM ReviewCards
                {baseWhere};
                """;
            summaryCmd.Parameters.AddWithValue("$asOfUtc", asOfIso);

            await using var reader = await summaryCmd.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
            {
                totalTracked = reader.GetInt32(0);
                dueCount = reader.GetInt32(1);
                leechCount = reader.GetInt32(2);
                if (!reader.IsDBNull(3))
                    nextDueAtUtc = ParseUtc(reader.GetString(3));
            }
        }

        var dueCards = new List<ReviewCardState>();
        await using (var pageCmd = conn.CreateCommand())
        {
            var dueClauses = new List<string>();
            AddBaseFilters(pageCmd, dueClauses);
            dueClauses.Add("NextDueAtUtc <= $asOfUtc");
            var dueWhere = $"WHERE {string.Join(" AND ", dueClauses)}";

            pageCmd.CommandText = $"""
                SELECT {CardSelectColumns}
                FROM ReviewCards
                {dueWhere}
                ORDER BY NextDueAtUtc ASC, Lapses DESC, WorkspaceId ASC, QuestionId ASC
                LIMIT $limit;
                """;
            pageCmd.Parameters.AddWithValue("$asOfUtc", asOfIso);
            pageCmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 500));

            await using var reader = await pageCmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                dueCards.Add(ReadCard(reader));
        }

        return new DueCardsPageResult(totalTracked, dueCount, leechCount, nextDueAtUtc, dueCards);
    }

    public async Task<IReadOnlyList<ReviewCardState>> GetAllCardsAsync(
        string? workspaceIdFilter = null,
        string? questionKindFilter = null,
        bool leechesOnly = false,
        CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);
        await using var conn = await OpenConfiguredConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();

        var clauses = new List<string>();
        if (!string.IsNullOrWhiteSpace(workspaceIdFilter))
        {
            clauses.Add("WorkspaceId = $wsId");
            cmd.Parameters.AddWithValue("$wsId", workspaceIdFilter.Trim());
        }
        if (!string.IsNullOrWhiteSpace(questionKindFilter))
        {
            clauses.Add("QuestionKind = $qKind");
            cmd.Parameters.AddWithValue("$qKind", questionKindFilter.Trim().ToLowerInvariant());
        }
        if (leechesOnly)
        {
            clauses.Add("IsLeech = 1");
        }

        var where = clauses.Count > 0 ? $"WHERE {string.Join(" AND ", clauses)}" : string.Empty;
        cmd.CommandText = $"""
            SELECT {CardSelectColumns}
            FROM ReviewCards
            {where}
            ORDER BY NextDueAtUtc ASC, Lapses DESC, WorkspaceId ASC, QuestionId ASC;
            """;

        var list = new List<ReviewCardState>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            list.Add(ReadCard(reader));
        return list;
    }

    public async Task<bool> RecordReportIngestionAtomicAsync(
        IngestedReportRecord reportRecord,
        IReadOnlyList<ReviewCardState> cardUpserts,
        IReadOnlyList<ReviewLogEntry> logEntries,
        IReadOnlyList<RekeyedCardReference>? rekeyedCards = null,
        CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);
        await using var conn = await OpenConfiguredConnectionAsync(cancellationToken);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(cancellationToken);

        await using (var dedupCmd = conn.CreateCommand())
        {
            dedupCmd.Transaction = tx;
            dedupCmd.CommandText = """
                INSERT OR IGNORE INTO IngestedReports (
                    WorkspaceId, CompletedAtUtc, SessionMode, IngestedAtUtc,
                    GradedAccuracyPercent, TotalDurationMs, Title,
                    GradedTotal, GradedCorrectFirstTry, GradedCorrectFinal, FlashcardTotal, WeakItemCount,
                    Subject, Topic
                )
                VALUES (
                    $wsId, $completedAtUtc, $sessionMode, $ingestedAtUtc,
                    $gradedAcc, $totalDurationMs, $title,
                    $gradedTotal, $gradedFirst, $gradedFinal, $flashcardTotal, $weakCount,
                    $subject, $topic
                );
                """;
            dedupCmd.Parameters.AddWithValue("$wsId", reportRecord.WorkspaceId);
            dedupCmd.Parameters.AddWithValue("$completedAtUtc", reportRecord.CompletedAtUtc);
            dedupCmd.Parameters.AddWithValue("$sessionMode", SessionModes.Normalize(reportRecord.SessionMode));
            dedupCmd.Parameters.AddWithValue("$ingestedAtUtc", reportRecord.IngestedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            dedupCmd.Parameters.AddWithValue("$gradedAcc", reportRecord.GradedAccuracyPercent);
            dedupCmd.Parameters.AddWithValue("$totalDurationMs", reportRecord.TotalDurationMs);
            dedupCmd.Parameters.AddWithValue("$title", string.IsNullOrWhiteSpace(reportRecord.Title) ? DBNull.Value : reportRecord.Title);
            dedupCmd.Parameters.AddWithValue("$gradedTotal", reportRecord.GradedTotal);
            dedupCmd.Parameters.AddWithValue("$gradedFirst", reportRecord.GradedCorrectFirstTry);
            dedupCmd.Parameters.AddWithValue("$gradedFinal", reportRecord.GradedCorrectFinal);
            dedupCmd.Parameters.AddWithValue("$flashcardTotal", reportRecord.FlashcardTotal);
            dedupCmd.Parameters.AddWithValue("$weakCount", reportRecord.WeakItemCount);
            dedupCmd.Parameters.AddWithValue("$subject", string.IsNullOrWhiteSpace(reportRecord.Subject) ? DBNull.Value : reportRecord.Subject);
            dedupCmd.Parameters.AddWithValue("$topic", string.IsNullOrWhiteSpace(reportRecord.Topic) ? DBNull.Value : reportRecord.Topic);
            int inserted = await dedupCmd.ExecuteNonQueryAsync(cancellationToken);
            if (inserted == 0)
            {
                await tx.RollbackAsync(cancellationToken);
                return false;
            }
        }

        if (rekeyedCards is { Count: > 0 })
        {
            foreach (var rk in rekeyedCards)
            {
                await using (var delOld = conn.CreateCommand())
                {
                    delOld.Transaction = tx;
                    delOld.CommandText = "DELETE FROM ReviewCards WHERE WorkspaceId = $wsId AND QuestionId = $oldQId;";
                    delOld.Parameters.AddWithValue("$wsId", rk.WorkspaceId);
                    delOld.Parameters.AddWithValue("$oldQId", rk.OldQuestionId);
                    await delOld.ExecuteNonQueryAsync(cancellationToken);
                }

                await using (var updLog = conn.CreateCommand())
                {
                    updLog.Transaction = tx;
                    updLog.CommandText = "UPDATE ReviewLog SET QuestionId = $newQId WHERE WorkspaceId = $wsId AND QuestionId = $oldQId;";
                    updLog.Parameters.AddWithValue("$wsId", rk.WorkspaceId);
                    updLog.Parameters.AddWithValue("$oldQId", rk.OldQuestionId);
                    updLog.Parameters.AddWithValue("$newQId", rk.NewQuestionId);
                    await updLog.ExecuteNonQueryAsync(cancellationToken);
                }
            }
        }

        foreach (var card in cardUpserts)
        {
            await using var upsertCmd = conn.CreateCommand();
            upsertCmd.Transaction = tx;
            upsertCmd.CommandText = """
                INSERT INTO ReviewCards (
                    WorkspaceId, QuestionId, RefKey, ComponentId, TopicTitle, QuestionKind,
                    IntervalDays, Multiplier, Reps, Lapses, IsLeech, LastReviewedAtUtc, NextDueAtUtc, LastOutcome,
                    Subject, Topic, Phase, Stability, Difficulty, ElapsedDays, ScheduledDays, SchedulerId, SchedulerParamsJson
                )
                VALUES (
                    $wsId, $qId, $refKey, $compId, $topicTitle, $qKind,
                    $intervalDays, $multiplier, $reps, $lapses, $isLeech, $lastReviewed, $nextDue, $lastOutcome,
                    $subject, $topic, $phase, $stability, $difficulty, $elapsedDays, $scheduledDays, $schedulerId, $schedulerParamsJson
                )
                ON CONFLICT(WorkspaceId, QuestionId) DO UPDATE SET
                    RefKey = COALESCE(excluded.RefKey, ReviewCards.RefKey),
                    ComponentId = COALESCE(excluded.ComponentId, ReviewCards.ComponentId),
                    TopicTitle = COALESCE(excluded.TopicTitle, ReviewCards.TopicTitle),
                    Subject = COALESCE(excluded.Subject, ReviewCards.Subject),
                    Topic = COALESCE(excluded.Topic, ReviewCards.Topic),
                    QuestionKind = excluded.QuestionKind,
                    IntervalDays = excluded.IntervalDays,
                    Multiplier = excluded.Multiplier,
                    Reps = excluded.Reps,
                    Lapses = excluded.Lapses,
                    IsLeech = excluded.IsLeech,
                    LastReviewedAtUtc = excluded.LastReviewedAtUtc,
                    NextDueAtUtc = excluded.NextDueAtUtc,
                    LastOutcome = excluded.LastOutcome,
                    Phase = excluded.Phase,
                    Stability = excluded.Stability,
                    Difficulty = excluded.Difficulty,
                    ElapsedDays = excluded.ElapsedDays,
                    ScheduledDays = excluded.ScheduledDays,
                    SchedulerId = excluded.SchedulerId,
                    SchedulerParamsJson = COALESCE(excluded.SchedulerParamsJson, ReviewCards.SchedulerParamsJson);
                """;
            upsertCmd.Parameters.AddWithValue("$wsId", card.WorkspaceId);
            upsertCmd.Parameters.AddWithValue("$qId", card.QuestionId);
            upsertCmd.Parameters.AddWithValue("$refKey", (object?)card.RefKey ?? DBNull.Value);
            upsertCmd.Parameters.AddWithValue("$compId", (object?)card.ComponentId ?? DBNull.Value);
            upsertCmd.Parameters.AddWithValue("$topicTitle", (object?)card.TopicTitle ?? DBNull.Value);
            upsertCmd.Parameters.AddWithValue("$qKind", card.QuestionKind);
            upsertCmd.Parameters.AddWithValue("$intervalDays", card.IntervalDays);
            upsertCmd.Parameters.AddWithValue("$multiplier", card.Multiplier);
            upsertCmd.Parameters.AddWithValue("$reps", card.Reps);
            upsertCmd.Parameters.AddWithValue("$lapses", card.Lapses);
            upsertCmd.Parameters.AddWithValue("$isLeech", card.IsLeech ? 1 : 0);
            upsertCmd.Parameters.AddWithValue("$lastReviewed",
                card.LastReviewedAtUtc.HasValue
                    ? card.LastReviewedAtUtc.Value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)
                    : DBNull.Value);
            upsertCmd.Parameters.AddWithValue("$nextDue", card.NextDueAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            upsertCmd.Parameters.AddWithValue("$lastOutcome", card.LastOutcome.HasValue ? card.LastOutcome.Value.ToString() : DBNull.Value);
            upsertCmd.Parameters.AddWithValue("$subject", (object?)card.Subject ?? DBNull.Value);
            upsertCmd.Parameters.AddWithValue("$topic", (object?)card.Topic ?? DBNull.Value);
            upsertCmd.Parameters.AddWithValue("$phase", (int)card.Phase);
            upsertCmd.Parameters.AddWithValue("$stability", card.Stability.HasValue ? card.Stability.Value : DBNull.Value);
            upsertCmd.Parameters.AddWithValue("$difficulty", card.Difficulty.HasValue ? card.Difficulty.Value : DBNull.Value);
            upsertCmd.Parameters.AddWithValue("$elapsedDays", card.ElapsedDays);
            upsertCmd.Parameters.AddWithValue("$scheduledDays", card.ScheduledDays);
            upsertCmd.Parameters.AddWithValue("$schedulerId", card.SchedulerId);
            upsertCmd.Parameters.AddWithValue("$schedulerParamsJson", (object?)card.SchedulerParamsJson ?? DBNull.Value);
            await upsertCmd.ExecuteNonQueryAsync(cancellationToken);
        }

        foreach (var log in logEntries)
        {
            var storedAttachments = await PersistResponseAttachmentsAsync(log.WorkspaceId, log.QuestionId, log.UserResponseAttachments, cancellationToken);
            await using var logCmd = conn.CreateCommand();
            logCmd.Transaction = tx;
            logCmd.CommandText = """
                INSERT INTO ReviewLog (
                    WorkspaceId, QuestionId, RefKey, QuestionKind, Outcome, SessionMode, ReviewedAtUtc,
                    PreviousIntervalDays, NewIntervalDays, PreviousMultiplier, NewMultiplier,
                    TimeSpentMs, SelectedDistractorsJson, MissedSubItemsJson, SourceSessionWorkspaceId,
                    StateBefore, StateAfter, ElapsedDays, ScheduledDays, IsSameDayReview,
                    RatingSource, UserResponse, ModelAnswerRevealed, RevealCount, AttachmentsJson
                )
                VALUES (
                    $wsId, $qId, $refKey, $qKind, $outcome, $sessionMode, $reviewedAt,
                    $prevInterval, $newInterval, $prevMultiplier, $newMultiplier,
                    $timeSpentMs, $distractorsJson, $missedSubJson, $sourceSessionWsId,
                    $stateBefore, $stateAfter, $elapsedDays, $scheduledDays, $isSameDayReview,
                    $ratingSource, $userResponse, $modelAnswerRevealed, $revealCount, $attachmentsJson
                );
                """;
            logCmd.Parameters.AddWithValue("$wsId", log.WorkspaceId);
            logCmd.Parameters.AddWithValue("$qId", log.QuestionId);
            logCmd.Parameters.AddWithValue("$refKey", (object?)log.RefKey ?? DBNull.Value);
            logCmd.Parameters.AddWithValue("$qKind", log.QuestionKind);
            logCmd.Parameters.AddWithValue("$outcome", log.Outcome.ToString());
            logCmd.Parameters.AddWithValue("$sessionMode", SessionModes.Normalize(log.SessionMode));
            logCmd.Parameters.AddWithValue("$reviewedAt", log.ReviewedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            logCmd.Parameters.AddWithValue("$prevInterval", log.PreviousIntervalDays);
            logCmd.Parameters.AddWithValue("$newInterval", log.NewIntervalDays);
            logCmd.Parameters.AddWithValue("$prevMultiplier", log.PreviousMultiplier);
            logCmd.Parameters.AddWithValue("$newMultiplier", log.NewMultiplier);
            logCmd.Parameters.AddWithValue("$timeSpentMs", log.TimeSpentMs);
            logCmd.Parameters.AddWithValue("$distractorsJson",
                log.SelectedDistractors is { Count: > 0 }
                    ? JsonSerializer.Serialize(log.SelectedDistractors, JsonOptions)
                    : DBNull.Value);
            logCmd.Parameters.AddWithValue("$missedSubJson",
                log.MissedSubItems is { Count: > 0 }
                    ? JsonSerializer.Serialize(log.MissedSubItems, JsonOptions)
                    : DBNull.Value);
            logCmd.Parameters.AddWithValue("$sourceSessionWsId",
                string.IsNullOrWhiteSpace(log.SourceSessionWorkspaceId) ? DBNull.Value : log.SourceSessionWorkspaceId);
            logCmd.Parameters.AddWithValue("$stateBefore", (int)log.StateBefore);
            logCmd.Parameters.AddWithValue("$stateAfter", (int)log.StateAfter);
            logCmd.Parameters.AddWithValue("$elapsedDays", log.ElapsedDays);
            logCmd.Parameters.AddWithValue("$scheduledDays", log.ScheduledDays);
            logCmd.Parameters.AddWithValue("$isSameDayReview", log.IsSameDayReview ? 1 : 0);
            logCmd.Parameters.AddWithValue("$ratingSource", ReviewRatingSource.Normalize(log.RatingSource));
            logCmd.Parameters.AddWithValue("$userResponse", string.IsNullOrWhiteSpace(log.UserResponse) ? DBNull.Value : log.UserResponse);
            logCmd.Parameters.AddWithValue("$modelAnswerRevealed", log.ModelAnswerRevealed.HasValue ? (log.ModelAnswerRevealed.Value ? 1 : 0) : DBNull.Value);
            logCmd.Parameters.AddWithValue("$revealCount", log.RevealCount.HasValue ? log.RevealCount.Value : DBNull.Value);
            logCmd.Parameters.AddWithValue("$attachmentsJson",
                storedAttachments is { Count: > 0 }
                    ? JsonSerializer.Serialize(storedAttachments, JsonOptions)
                    : DBNull.Value);
            await logCmd.ExecuteNonQueryAsync(cancellationToken);
        }

        await tx.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<int> PruneCardsAsync(
        IReadOnlyCollection<(string WorkspaceId, string QuestionId)> cardsToRemove,
        CancellationToken cancellationToken = default)
    {
        if (cardsToRemove is not { Count: > 0 })
            return 0;

        await EnsureInitializedAsync(cancellationToken);
        await using var conn = await OpenConfiguredConnectionAsync(cancellationToken);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(cancellationToken);

        int removed = 0;
        foreach (var (wsId, qId) in cardsToRemove)
        {
            await using (var logDel = conn.CreateCommand())
            {
                logDel.Transaction = tx;
                logDel.CommandText = "DELETE FROM ReviewLog WHERE WorkspaceId = $wsId AND QuestionId = $qId;";
                logDel.Parameters.AddWithValue("$wsId", wsId);
                logDel.Parameters.AddWithValue("$qId", qId);
                await logDel.ExecuteNonQueryAsync(cancellationToken);
            }

            await using var cardDel = conn.CreateCommand();
            cardDel.Transaction = tx;
            cardDel.CommandText = "DELETE FROM ReviewCards WHERE WorkspaceId = $wsId AND QuestionId = $qId;";
            cardDel.Parameters.AddWithValue("$wsId", wsId);
            cardDel.Parameters.AddWithValue("$qId", qId);
            removed += await cardDel.ExecuteNonQueryAsync(cancellationToken);
        }

        await tx.CommitAsync(cancellationToken);
        return removed;
    }

    public async Task<int> ReconcileWorkspaceRefKeysAsync(
        string workspaceId,
        IReadOnlyList<RefKeyIdentityMapping> currentQuestions,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(workspaceId) || currentQuestions is not { Count: > 0 })
            return 0;

        await EnsureInitializedAsync(cancellationToken);
        await using var conn = await OpenConfiguredConnectionAsync(cancellationToken);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(cancellationToken);

        var wsId = workspaceId.Trim();
        var existingCards = new List<ReviewCardState>();
        await using (var selectCmd = conn.CreateCommand())
        {
            selectCmd.Transaction = tx;
            selectCmd.CommandText = $"""
                SELECT {CardSelectColumns}
                FROM ReviewCards
                WHERE WorkspaceId = $wsId;
                """;
            selectCmd.Parameters.AddWithValue("$wsId", wsId);
            await using var reader = await selectCmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                existingCards.Add(ReadCard(reader));
        }

        if (existingCards.Count == 0)
        {
            await tx.CommitAsync(cancellationToken);
            return 0;
        }

        var existingByQId = existingCards.ToDictionary(c => c.QuestionId, StringComparer.Ordinal);
        var existingByRefKey = existingCards
            .Where(c => !string.IsNullOrWhiteSpace(c.RefKey))
            .GroupBy(c => c.RefKey!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.LastReviewedAtUtc).First(), StringComparer.OrdinalIgnoreCase);

        int reconciled = 0;
        foreach (var mapping in currentQuestions)
        {
            if (string.IsNullOrWhiteSpace(mapping.QuestionId))
                continue;

            var newQId = mapping.QuestionId.Trim();
            var normRefKey = string.IsNullOrWhiteSpace(mapping.RefKey) ? null : mapping.RefKey.Trim().ToLowerInvariant();
            var normKind = SlideOutcomeMapper.NormalizeQuestionKind(mapping.QuestionKind);

            if (existingByQId.TryGetValue(newQId, out var sameIdCard))
            {
                if (!string.Equals(sameIdCard.RefKey, normRefKey, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(sameIdCard.ComponentId, mapping.ComponentId, StringComparison.Ordinal) ||
                    !string.Equals(sameIdCard.TopicTitle, mapping.TopicTitle, StringComparison.Ordinal))
                {
                    await using var metaCmd = conn.CreateCommand();
                    metaCmd.Transaction = tx;
                    metaCmd.CommandText = """
                        UPDATE ReviewCards
                        SET RefKey = COALESCE($refKey, RefKey),
                            ComponentId = COALESCE($compId, ComponentId),
                            TopicTitle = COALESCE($topicTitle, TopicTitle),
                            QuestionKind = $qKind
                        WHERE WorkspaceId = $wsId AND QuestionId = $qId;
                        """;
                    metaCmd.Parameters.AddWithValue("$refKey", (object?)normRefKey ?? DBNull.Value);
                    metaCmd.Parameters.AddWithValue("$compId", (object?)mapping.ComponentId ?? DBNull.Value);
                    metaCmd.Parameters.AddWithValue("$topicTitle", (object?)mapping.TopicTitle ?? DBNull.Value);
                    metaCmd.Parameters.AddWithValue("$qKind", normKind);
                    metaCmd.Parameters.AddWithValue("$wsId", wsId);
                    metaCmd.Parameters.AddWithValue("$qId", newQId);
                    await metaCmd.ExecuteNonQueryAsync(cancellationToken);
                }
                continue;
            }

            if (normRefKey is null || !existingByRefKey.TryGetValue(normRefKey, out var matchedByRef))
                continue;

            if (string.Equals(matchedByRef.QuestionId, newQId, StringComparison.Ordinal))
                continue;

            await using (var updCard = conn.CreateCommand())
            {
                updCard.Transaction = tx;
                updCard.CommandText = """
                    UPDATE ReviewCards
                    SET QuestionId = $newQId,
                        ComponentId = COALESCE($compId, ComponentId),
                        TopicTitle = COALESCE($topicTitle, TopicTitle),
                        QuestionKind = $qKind
                    WHERE WorkspaceId = $wsId AND QuestionId = $oldQId;
                    """;
                updCard.Parameters.AddWithValue("$newQId", newQId);
                updCard.Parameters.AddWithValue("$compId", (object?)mapping.ComponentId ?? DBNull.Value);
                updCard.Parameters.AddWithValue("$topicTitle", (object?)mapping.TopicTitle ?? DBNull.Value);
                updCard.Parameters.AddWithValue("$qKind", normKind);
                updCard.Parameters.AddWithValue("$wsId", wsId);
                updCard.Parameters.AddWithValue("$oldQId", matchedByRef.QuestionId);
                await updCard.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var updLog = conn.CreateCommand())
            {
                updLog.Transaction = tx;
                updLog.CommandText = """
                    UPDATE ReviewLog
                    SET QuestionId = $newQId, RefKey = COALESCE($refKey, RefKey)
                    WHERE WorkspaceId = $wsId AND QuestionId = $oldQId;
                    """;
                updLog.Parameters.AddWithValue("$newQId", newQId);
                updLog.Parameters.AddWithValue("$refKey", (object?)normRefKey ?? DBNull.Value);
                updLog.Parameters.AddWithValue("$wsId", wsId);
                updLog.Parameters.AddWithValue("$oldQId", matchedByRef.QuestionId);
                await updLog.ExecuteNonQueryAsync(cancellationToken);
            }

            existingByQId.Remove(matchedByRef.QuestionId);
            existingByQId[newQId] = matchedByRef;
            reconciled++;
        }

        await tx.CommitAsync(cancellationToken);
        return reconciled;
    }

    public async Task UpsertExamTargetAsync(ExamTargetDto target, CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);
        await using var conn = await OpenConfiguredConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO ExamTargets (WorkspaceId, ExamName, TargetDateUtc, DailyCap, UpdatedAtUtc)
            VALUES ($wsId, $examName, $targetDateUtc, $dailyCap, $updatedAtUtc)
            ON CONFLICT(WorkspaceId) DO UPDATE SET
                ExamName = excluded.ExamName,
                TargetDateUtc = excluded.TargetDateUtc,
                DailyCap = excluded.DailyCap,
                UpdatedAtUtc = excluded.UpdatedAtUtc;
            """;
        cmd.Parameters.AddWithValue("$wsId", target.WorkspaceId);
        cmd.Parameters.AddWithValue("$examName", target.ExamName);
        cmd.Parameters.AddWithValue("$targetDateUtc", target.TargetDateUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$dailyCap", target.DailyCap);
        cmd.Parameters.AddWithValue("$updatedAtUtc", target.UpdatedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<bool> DeleteExamTargetAsync(string workspaceId, CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);
        await using var conn = await OpenConfiguredConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM ExamTargets WHERE WorkspaceId = $wsId;";
        cmd.Parameters.AddWithValue("$wsId", workspaceId);
        return await cmd.ExecuteNonQueryAsync(cancellationToken) > 0;
    }

    public async Task DeleteWorkspaceDataAsync(string workspaceId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(workspaceId))
            return;

        await EnsureInitializedAsync(cancellationToken);
        await using var conn = await OpenConfiguredConnectionAsync(cancellationToken);
        await using var tx = await conn.BeginTransactionAsync(cancellationToken);
        var wsId = workspaceId.Trim();

        await using (var delLog = conn.CreateCommand())
        {
            delLog.Transaction = (SqliteTransaction)tx;
            delLog.CommandText = "DELETE FROM ReviewLog WHERE WorkspaceId = $wsId OR SourceSessionWorkspaceId = $wsId;";
            delLog.Parameters.AddWithValue("$wsId", wsId);
            await delLog.ExecuteNonQueryAsync(cancellationToken);
        }

        await using (var delCards = conn.CreateCommand())
        {
            delCards.Transaction = (SqliteTransaction)tx;
            delCards.CommandText = "DELETE FROM ReviewCards WHERE WorkspaceId = $wsId;";
            delCards.Parameters.AddWithValue("$wsId", wsId);
            await delCards.ExecuteNonQueryAsync(cancellationToken);
        }

        await using (var delReports = conn.CreateCommand())
        {
            delReports.Transaction = (SqliteTransaction)tx;
            delReports.CommandText = "DELETE FROM IngestedReports WHERE WorkspaceId = $wsId;";
            delReports.Parameters.AddWithValue("$wsId", wsId);
            await delReports.ExecuteNonQueryAsync(cancellationToken);
        }

        await using (var delExams = conn.CreateCommand())
        {
            delExams.Transaction = (SqliteTransaction)tx;
            delExams.CommandText = "DELETE FROM ExamTargets WHERE WorkspaceId = $wsId;";
            delExams.Parameters.AddWithValue("$wsId", wsId);
            await delExams.ExecuteNonQueryAsync(cancellationToken);
        }

        await using (var delFeedback = conn.CreateCommand())
        {
            delFeedback.Transaction = (SqliteTransaction)tx;
            delFeedback.CommandText = "DELETE FROM ReviewFeedback WHERE WorkspaceId = $wsId;";
            delFeedback.Parameters.AddWithValue("$wsId", wsId);
            await delFeedback.ExecuteNonQueryAsync(cancellationToken);
        }

        await tx.CommitAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ExamTargetDto>> GetExamTargetsAsync(
        string? workspaceIdFilter = null,
        CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);
        await using var conn = await OpenConfiguredConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        var where = !string.IsNullOrWhiteSpace(workspaceIdFilter) ? "WHERE WorkspaceId = $wsId" : string.Empty;
        cmd.CommandText = $"""
            SELECT WorkspaceId, ExamName, TargetDateUtc, DailyCap, UpdatedAtUtc
            FROM ExamTargets
            {where}
            ORDER BY TargetDateUtc ASC, WorkspaceId ASC;
            """;
        if (!string.IsNullOrWhiteSpace(workspaceIdFilter))
            cmd.Parameters.AddWithValue("$wsId", workspaceIdFilter.Trim());

        var list = new List<ExamTargetDto>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(new ExamTargetDto(
                reader.GetString(0),
                reader.GetString(1),
                ParseUtc(reader.GetString(2)),
                reader.GetInt32(3),
                ParseUtc(reader.GetString(4))));
        }
        return list;
    }

    public async Task<IReadOnlyList<WeakCardDiagnosticDto>> GetWeakCardDiagnosticsAsync(
        string? workspaceIdFilter = null,
        int limit = 25,
        bool leechesOnly = false,
        IReadOnlyList<string>? workspaceIdsFilter = null,
        string? questionKindFilter = null,
        CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);
        await using var conn = await OpenConfiguredConnectionAsync(cancellationToken);
        var wsFilter = string.IsNullOrWhiteSpace(workspaceIdFilter) ? null : workspaceIdFilter.Trim();
        IReadOnlyList<string>? wsListFilter = wsFilter is not null
            ? [wsFilter]
            : workspaceIdsFilter is not null
                ? workspaceIdsFilter.Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim()).Distinct(StringComparer.Ordinal).ToList()
                : null;
        return await QueryWeakCardDiagnosticsInternalAsync(conn, wsListFilter, Math.Clamp(limit, 1, 200), leechesOnly, questionKindFilter, cancellationToken);
    }

    public async Task AddFeedbackAsync(
        ReviewFeedbackRecord feedback,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(feedback);
        await EnsureInitializedAsync(cancellationToken);
        await using var conn = await OpenConfiguredConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO ReviewFeedback (
                FeedbackId, WorkspaceId, QuestionId, RefKey, ReviewLogId, CreatedAtUtc,
                Source, SuggestedOutcome, ScorePercent, MatchedKeyPointsJson, MissedKeyPointsJson,
                CritiqueMarkdown, RecommendedAction
            )
            VALUES (
                $id, $wsId, $qId, $refKey, $logId, $createdAt,
                $source, $suggestedOutcome, $scorePercent, $matchedJson, $missedJson,
                $critique, $action
            );
            """;
        cmd.Parameters.AddWithValue("$id", feedback.FeedbackId);
        cmd.Parameters.AddWithValue("$wsId", feedback.WorkspaceId);
        cmd.Parameters.AddWithValue("$qId", feedback.QuestionId);
        cmd.Parameters.AddWithValue("$refKey", (object?)feedback.RefKey ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$logId", feedback.ReviewLogId.HasValue ? feedback.ReviewLogId.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("$createdAt", feedback.CreatedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$source", feedback.Source);
        cmd.Parameters.AddWithValue("$suggestedOutcome", feedback.SuggestedOutcome.HasValue ? feedback.SuggestedOutcome.Value.ToString() : DBNull.Value);
        cmd.Parameters.AddWithValue("$scorePercent", feedback.ScorePercent.HasValue ? feedback.ScorePercent.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("$matchedJson", feedback.MatchedKeyPoints is { Count: > 0 } ? JsonSerializer.Serialize(feedback.MatchedKeyPoints, JsonOptions) : DBNull.Value);
        cmd.Parameters.AddWithValue("$missedJson", feedback.MissedKeyPoints is { Count: > 0 } ? JsonSerializer.Serialize(feedback.MissedKeyPoints, JsonOptions) : DBNull.Value);
        cmd.Parameters.AddWithValue("$critique", feedback.CritiqueMarkdown);
        cmd.Parameters.AddWithValue("$action", (object?)feedback.RecommendedAction ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ReviewFeedbackRecord>> GetFeedbackAsync(
        string? workspaceIdFilter = null,
        string? questionIdFilter = null,
        int limit = 25,
        CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);
        await using var conn = await OpenConfiguredConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        var clauses = new List<string>();
        if (!string.IsNullOrWhiteSpace(workspaceIdFilter))
        {
            clauses.Add("WorkspaceId = $wsId");
            cmd.Parameters.AddWithValue("$wsId", workspaceIdFilter.Trim());
        }
        if (!string.IsNullOrWhiteSpace(questionIdFilter))
        {
            clauses.Add("QuestionId = $qId");
            cmd.Parameters.AddWithValue("$qId", questionIdFilter.Trim());
        }
        var where = clauses.Count > 0 ? $"WHERE {string.Join(" AND ", clauses)}" : string.Empty;
        cmd.CommandText = $"""
            SELECT FeedbackId, WorkspaceId, QuestionId, RefKey, ReviewLogId, CreatedAtUtc,
                   Source, SuggestedOutcome, ScorePercent, MatchedKeyPointsJson, MissedKeyPointsJson,
                   CritiqueMarkdown, RecommendedAction
            FROM ReviewFeedback
            {where}
            ORDER BY CreatedAtUtc DESC, rowid DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 200));

        var list = new List<ReviewFeedbackRecord>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            ReviewOutcome? suggested = !reader.IsDBNull(7) && Enum.TryParse<ReviewOutcome>(reader.GetString(7), ignoreCase: true, out var parsed)
                ? parsed
                : null;
            IReadOnlyList<string>? matched = !reader.IsDBNull(9) ? JsonSerializer.Deserialize<List<string>>(reader.GetString(9), JsonOptions) : null;
            IReadOnlyList<string>? missed = !reader.IsDBNull(10) ? JsonSerializer.Deserialize<List<string>>(reader.GetString(10), JsonOptions) : null;

            list.Add(new ReviewFeedbackRecord(
                FeedbackId: reader.GetString(0),
                WorkspaceId: reader.GetString(1),
                QuestionId: reader.GetString(2),
                RefKey: reader.IsDBNull(3) ? null : reader.GetString(3),
                ReviewLogId: reader.IsDBNull(4) ? null : reader.GetInt64(4),
                CreatedAtUtc: ParseUtc(reader.GetString(5)),
                Source: reader.GetString(6),
                SuggestedOutcome: suggested,
                ScorePercent: reader.IsDBNull(8) ? null : reader.GetDouble(8),
                MatchedKeyPoints: matched,
                MissedKeyPoints: missed,
                CritiqueMarkdown: reader.GetString(11),
                RecommendedAction: reader.IsDBNull(12) ? null : reader.GetString(12)));
        }
        return list;
    }

    public async Task<IReadOnlyDictionary<(string WorkspaceId, string QuestionId), LatestResponseSnapshotDto>> GetLatestResponsesByCardAsync(
        IReadOnlyCollection<(string WorkspaceId, string QuestionId)> cardKeys,
        CancellationToken cancellationToken = default)
    {
        var result = new Dictionary<(string WorkspaceId, string QuestionId), LatestResponseSnapshotDto>();
        if (cardKeys is not { Count: > 0 })
            return result;

        await EnsureInitializedAsync(cancellationToken);
        await using var conn = await OpenConfiguredConnectionAsync(cancellationToken);
        foreach (var (wsId, qId) in cardKeys.Distinct())
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT UserResponse, ModelAnswerRevealed, RevealCount, ReviewedAtUtc, AttachmentsJson
                FROM ReviewLog
                WHERE WorkspaceId = $wsId AND QuestionId = $qId
                  AND (UserResponse IS NOT NULL OR ModelAnswerRevealed IS NOT NULL OR RevealCount IS NOT NULL OR AttachmentsJson IS NOT NULL)
                ORDER BY Id DESC
                LIMIT 1;
                """;
            cmd.Parameters.AddWithValue("$wsId", wsId);
            cmd.Parameters.AddWithValue("$qId", qId);
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
            {
                IReadOnlyList<ResponseAttachmentDto>? attachments = null;
                if (!reader.IsDBNull(4))
                {
                    try
                    {
                        attachments = JsonSerializer.Deserialize<List<ResponseAttachmentDto>>(reader.GetString(4), JsonOptions);
                    }
                    catch
                    {
                        attachments = null;
                    }
                }
                result[(wsId, qId)] = new LatestResponseSnapshotDto(
                    wsId,
                    qId,
                    reader.IsDBNull(0) ? null : reader.GetString(0),
                    reader.IsDBNull(1) ? null : reader.GetInt32(1) != 0,
                    reader.IsDBNull(2) ? null : reader.GetInt32(2),
                    ParseUtc(reader.GetString(3)),
                    attachments);
            }
        }
        return result;
    }

    public async Task<int> RecalculateLeechesAsync(int leechThreshold, CancellationToken cancellationToken = default)
    {
        int threshold = Math.Clamp(leechThreshold, 1, 50);
        await EnsureInitializedAsync(cancellationToken);
        await using var conn = await OpenConfiguredConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE ReviewCards
            SET IsLeech = CASE WHEN Lapses >= $threshold THEN 1 ELSE 0 END;
            SELECT COUNT(*) FROM ReviewCards WHERE IsLeech = 1;
            """;
        cmd.Parameters.AddWithValue("$threshold", threshold);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
    }

    public async Task<AnalyticsDashboardResponse> GetDashboardSnapshotAsync(
        string? workspaceIdFilter = null,
        int? windowDays = 30,
        DateTimeOffset? asOfUtc = null,
        int leechThreshold = ReviewCardState.DefaultLeechThreshold,
        IReadOnlyList<string>? workspaceIdsFilter = null,
        CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);
        await using var conn = await OpenConfiguredConnectionAsync(cancellationToken);

        var now = (asOfUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var todayStart = new DateTimeOffset(now.Year, now.Month, now.Day, 0, 0, 0, TimeSpan.Zero);
        var todayEnd = todayStart.AddDays(1);
        var windowStart = windowDays.HasValue ? now.AddDays(-windowDays.Value) : (DateTimeOffset?)null;
        var wsFilter = string.IsNullOrWhiteSpace(workspaceIdFilter) ? null : workspaceIdFilter.Trim();
        IReadOnlyList<string>? wsListFilter = wsFilter is not null
            ? [wsFilter]
            : workspaceIdsFilter is not null
                ? workspaceIdsFilter.Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim()).Distinct(StringComparer.Ordinal).ToList()
                : null;

        // 1. Tracked workspace list (unfiltered, so the UI dropdown always offers all workspaces)
        var trackedWorkspaces = new List<string>();
        await using (var wsCmd = conn.CreateCommand())
        {
            wsCmd.CommandText = """
                SELECT DISTINCT WorkspaceId FROM (
                    SELECT WorkspaceId FROM ReviewCards
                    UNION
                    SELECT WorkspaceId FROM IngestedReports
                    UNION
                    SELECT WorkspaceId FROM ExamTargets
                )
                ORDER BY WorkspaceId ASC;
                """;
            await using var r = await wsCmd.ExecuteReaderAsync(cancellationToken);
            while (await r.ReadAsync(cancellationToken))
                trackedWorkspaces.Add(r.GetString(0));
        }

        // 2. Load filtered cards for KPI, 14-day forecast, and Topic Mastery
        var cards = await LoadCardsInternalAsync(conn, wsListFilter, cancellationToken);
        int totalTrackedCards = cards.Count;
        int dueTodayCount = cards.Count(c => c.NextDueAtUtc <= todayEnd);
        int overdueCount = cards.Count(c => c.NextDueAtUtc < todayStart);
        int activeLeechCount = cards.Count(c => c.Lapses >= leechThreshold || c.IsLeech);

        // 14-day forecast (day 0 = today incl. overdue; days 1..13 = future daily buckets)
        var forecast = new List<ForecastDayPointDto>(14);
        for (int d = 0; d < 14; d++)
        {
            var bucketStart = todayStart.AddDays(d);
            var bucketEnd = bucketStart.AddDays(1);
            int count = d == 0
                ? cards.Count(c => c.NextDueAtUtc < bucketEnd)
                : cards.Count(c => c.NextDueAtUtc >= bucketStart && c.NextDueAtUtc < bucketEnd);
            forecast.Add(new ForecastDayPointDto(bucketStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), count));
        }

        // Topic Mastery rollup
        var topicMastery = cards
            .GroupBy(c => (c.WorkspaceId, ComponentId: c.ComponentId ?? string.Empty, TopicTitle: c.TopicTitle ?? c.WorkspaceId))
            .Select(g =>
            {
                int count = g.Count();
                int mastered = g.Count(c => c.Reps >= 2 && c.IntervalDays >= 3.0 && c.Lapses < leechThreshold);
                int due = g.Count(c => c.NextDueAtUtc <= todayEnd);
                int leeches = g.Count(c => c.Lapses >= leechThreshold || c.IsLeech);
                double masteryPct = count > 0 ? Math.Round((mastered * 100.0) / count, 1) : 0.0;
                double avgMult = count > 0 ? Math.Round(g.Average(c => c.Multiplier), 2) : ReviewCardState.DefaultMultiplier;
                return new TopicMasteryDto(
                    g.Key.WorkspaceId,
                    string.IsNullOrEmpty(g.Key.ComponentId) ? null : g.Key.ComponentId,
                    g.Key.TopicTitle,
                    count,
                    mastered,
                    due,
                    leeches,
                    masteryPct,
                    avgMult);
            })
            .OrderBy(t => t.MasteryPercent)
            .ThenByDescending(t => t.DueCount)
            .ThenBy(t => t.TopicTitle, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // 3. ReviewLog streaks (all-time active days) + daily accuracy trend (within window)
        var allReviewDates = new SortedSet<DateOnly>();
        var trendByDay = new Dictionary<string, (int Total, int Passed)>(StringComparer.Ordinal);
        int totalReviewsInWindow = 0;

        await using (var logCmd = conn.CreateCommand())
        {
            var where = BuildWorkspaceWhereClause(logCmd, wsListFilter, prefixWhere: true);
            logCmd.CommandText = $"""
                SELECT ReviewedAtUtc, Outcome
                FROM ReviewLog
                {where}
                ORDER BY ReviewedAtUtc ASC;
                """;

            await using var reader = await logCmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var reviewedAt = ParseUtc(reader.GetString(0));
                var outcomeStr = reader.GetString(1);
                allReviewDates.Add(DateOnly.FromDateTime(reviewedAt.UtcDateTime));

                if (!windowStart.HasValue || reviewedAt >= windowStart.Value)
                {
                    totalReviewsInWindow++;
                    var dayKey = reviewedAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    bool passed = !string.Equals(outcomeStr, nameof(ReviewOutcome.Again), StringComparison.OrdinalIgnoreCase);
                    trendByDay.TryGetValue(dayKey, out var cur);
                    trendByDay[dayKey] = (cur.Total + 1, cur.Passed + (passed ? 1 : 0));
                }
            }
        }

        var (currentStreak, bestStreak) = ComputeStreaks(allReviewDates, DateOnly.FromDateTime(now.UtcDateTime));
        var accuracyTrend = trendByDay
            .OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => new AccuracyTrendPointDto(
                kv.Key,
                kv.Value.Total,
                kv.Value.Passed,
                kv.Value.Total > 0 ? Math.Round((kv.Value.Passed * 100.0) / kv.Value.Total, 1) : 0.0))
            .ToList();

        // 4. Recent IngestedReports for first-try/final accuracy & Session History table
        var recentSessions = new List<IngestedSessionSummaryDto>();
        long windowGradedTotal = 0;
        long windowGradedFirst = 0;
        long windowGradedFinal = 0;
        int sessionsInWindow = 0;

        await using (var repCmd = conn.CreateCommand())
        {
            var where = BuildWorkspaceWhereClause(repCmd, wsListFilter, prefixWhere: true);
            repCmd.CommandText = $"""
                SELECT WorkspaceId, Title, CompletedAtUtc, SessionMode, GradedAccuracyPercent, TotalDurationMs,
                       GradedTotal, GradedCorrectFirstTry, GradedCorrectFinal, FlashcardTotal, WeakItemCount,
                       Subject, Topic, IngestedAtUtc
                FROM IngestedReports
                {where}
                ORDER BY CompletedAtUtc DESC
                LIMIT 100;
                """;

            await using var reader = await repCmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var summary = new IngestedSessionSummaryDto(
                    reader.GetString(0),
                    reader.IsDBNull(1) ? null : reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetDouble(4),
                    reader.GetInt64(5),
                    reader.GetInt32(6),
                    reader.GetInt32(7),
                    reader.GetInt32(8),
                    reader.GetInt32(9),
                    reader.GetInt32(10),
                    reader.FieldCount > 11 && !reader.IsDBNull(11) ? reader.GetString(11) : null,
                    reader.FieldCount > 12 && !reader.IsDBNull(12) ? reader.GetString(12) : null);

                bool hasCompDt = DateTimeOffset.TryParse(
                    summary.CompletedAtUtc,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out var compDt);
                if (!hasCompDt && reader.FieldCount > 13 && !reader.IsDBNull(13))
                {
                    hasCompDt = DateTimeOffset.TryParse(
                        reader.GetString(13),
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                        out compDt);
                }

                if (hasCompDt)
                {
                    if (!windowStart.HasValue || compDt >= windowStart.Value)
                    {
                        sessionsInWindow++;
                        windowGradedTotal += summary.GradedTotal;
                        windowGradedFirst += summary.GradedCorrectFirstTry;
                        windowGradedFinal += summary.GradedCorrectFinal;
                    }
                }
                else if (!windowStart.HasValue)
                {
                    sessionsInWindow++;
                    windowGradedTotal += summary.GradedTotal;
                    windowGradedFirst += summary.GradedCorrectFirstTry;
                    windowGradedFinal += summary.GradedCorrectFinal;
                }

                if (recentSessions.Count < 40)
                    recentSessions.Add(summary);
            }
        }

        double recentFirstAcc = windowGradedTotal > 0 ? Math.Round((windowGradedFirst * 100.0) / windowGradedTotal, 1) : 0.0;
        double recentFinalAcc = windowGradedTotal > 0 ? Math.Round((windowGradedFinal * 100.0) / windowGradedTotal, 1) : 0.0;

        // 5. Weak & Leech Diagnostics + Exam Targets
        var weakCards = await QueryWeakCardDiagnosticsInternalAsync(conn, wsListFilter, limit: 40, leechesOnly: false, questionKindFilter: null, cancellationToken);
        var allExamTargets = await GetExamTargetsAsync(wsFilter, cancellationToken);
        IReadOnlyList<ExamTargetDto> examTargets = wsListFilter is null
            ? allExamTargets
            : allExamTargets.Where(t => wsListFilter.Contains(t.WorkspaceId, StringComparer.Ordinal)).ToList();

        var kpis = new AnalyticsKpiSummaryDto(
            TotalTrackedCards: totalTrackedCards,
            DueTodayCount: dueTodayCount,
            OverdueCount: overdueCount,
            CurrentStreakDays: currentStreak,
            BestStreakDays: bestStreak,
            RecentFirstTryAccuracyPercent: recentFirstAcc,
            RecentFinalAccuracyPercent: recentFinalAcc,
            ActiveLeechCount: activeLeechCount,
            TotalReviewsInWindow: totalReviewsInWindow,
            SessionsInWindow: sessionsInWindow);

        return new AnalyticsDashboardResponse(
            WorkspaceFilter: wsFilter,
            WindowDays: windowDays,
            LeechThreshold: leechThreshold,
            Kpis: kpis,
            Forecast14Days: forecast,
            AccuracyTrend: accuracyTrend,
            TopicMastery: topicMastery,
            WeakCards: weakCards,
            ExamTargets: examTargets,
            RecentSessions: recentSessions,
            TrackedWorkspaceIds: trackedWorkspaces);
    }

    private static string BuildWorkspaceWhereClause(
        SqliteCommand cmd,
        IReadOnlyList<string>? wsListFilter,
        bool prefixWhere)
    {
        if (wsListFilter is null)
            return string.Empty;

        string expr;
        if (wsListFilter.Count == 0)
        {
            expr = "1 = 0";
        }
        else if (wsListFilter.Count == 1)
        {
            cmd.Parameters.AddWithValue("$ws0", wsListFilter[0]);
            expr = "WorkspaceId = $ws0";
        }
        else
        {
            var names = new List<string>(wsListFilter.Count);
            for (int i = 0; i < wsListFilter.Count; i++)
            {
                var p = $"$ws{i}";
                cmd.Parameters.AddWithValue(p, wsListFilter[i]);
                names.Add(p);
            }
            expr = $"WorkspaceId IN ({string.Join(", ", names)})";
        }

        return prefixWhere ? $"WHERE {expr}" : expr;
    }

    private static async Task<List<ReviewCardState>> LoadCardsInternalAsync(
        SqliteConnection conn,
        IReadOnlyList<string>? wsListFilter,
        CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        var where = BuildWorkspaceWhereClause(cmd, wsListFilter, prefixWhere: true);
        cmd.CommandText = $"""
            SELECT {CardSelectColumns}
            FROM ReviewCards
            {where}
            ORDER BY NextDueAtUtc ASC, Lapses DESC;
            """;

        var list = new List<ReviewCardState>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            list.Add(ReadCard(reader));
        return list;
    }

    private static async Task<IReadOnlyList<WeakCardDiagnosticDto>> QueryWeakCardDiagnosticsInternalAsync(
        SqliteConnection conn,
        IReadOnlyList<string>? wsListFilter,
        int limit,
        bool leechesOnly,
        string? questionKindFilter,
        CancellationToken ct)
    {
        var candidateCards = new List<ReviewCardState>();
        await using (var cardCmd = conn.CreateCommand())
        {
            var clauses = new List<string>();
            var wsClause = BuildWorkspaceWhereClause(cardCmd, wsListFilter, prefixWhere: false);
            if (!string.IsNullOrEmpty(wsClause))
                clauses.Add(wsClause);
            var normalizedKind = string.IsNullOrWhiteSpace(questionKindFilter) ? null : questionKindFilter.Trim().ToLowerInvariant();
            if (normalizedKind is not null)
            {
                clauses.Add("QuestionKind = $qKind");
                cardCmd.Parameters.AddWithValue("$qKind", normalizedKind);
            }
            if (leechesOnly)
                clauses.Add("IsLeech = 1");
            else if (!string.Equals(normalizedKind, "free-recall", StringComparison.Ordinal))
                clauses.Add("(IsLeech = 1 OR Lapses > 0 OR Multiplier < 2.0 OR LastOutcome IN ('Again', 'Hard'))");

            var where = clauses.Count > 0 ? $"WHERE {string.Join(" AND ", clauses)}" : string.Empty;
            cardCmd.CommandText = $"""
                SELECT {CardSelectColumns}
                FROM ReviewCards
                {where}
                ORDER BY IsLeech DESC, Lapses DESC, Multiplier ASC, NextDueAtUtc ASC
                LIMIT $limit;
                """;
            cardCmd.Parameters.AddWithValue("$limit", limit);

            await using var reader = await cardCmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                candidateCards.Add(ReadCard(reader));
        }

        if (candidateCards.Count == 0)
            return [];

        var results = new List<WeakCardDiagnosticDto>(candidateCards.Count);
        foreach (var card in candidateCards)
        {
            long totalTimeMs = 0;
            int reviewCount = 0;
            var distractorCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var missedSubCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            await using (var logCmd = conn.CreateCommand())
            {
                logCmd.CommandText = """
                    SELECT TimeSpentMs, SelectedDistractorsJson, MissedSubItemsJson
                    FROM ReviewLog
                    WHERE WorkspaceId = $wsId AND QuestionId = $qId
                    ORDER BY Id DESC
                    LIMIT 50;
                    """;
                logCmd.Parameters.AddWithValue("$wsId", card.WorkspaceId);
                logCmd.Parameters.AddWithValue("$qId", card.QuestionId);

                await using var lr = await logCmd.ExecuteReaderAsync(ct);
                while (await lr.ReadAsync(ct))
                {
                    reviewCount++;
                    totalTimeMs += lr.GetInt64(0);
                    if (!lr.IsDBNull(1))
                    {
                        try
                        {
                            var distractors = JsonSerializer.Deserialize<List<string>>(lr.GetString(1), JsonOptions);
                            if (distractors is not null)
                            {
                                foreach (var d in distractors)
                                {
                                    if (!string.IsNullOrWhiteSpace(d))
                                        distractorCounts[d] = distractorCounts.GetValueOrDefault(d) + 1;
                                }
                            }
                        }
                        catch { }
                    }
                    if (!lr.IsDBNull(2))
                    {
                        try
                        {
                            var subs = JsonSerializer.Deserialize<List<SubItemResult>>(lr.GetString(2), JsonOptions);
                            if (subs is not null)
                            {
                                foreach (var s in subs)
                                {
                                    if (s is null || s.Passed) continue;
                                    var label = !string.IsNullOrWhiteSpace(s.Label) ? s.Label! : s.SubItemId;
                                    if (!string.IsNullOrWhiteSpace(label))
                                        missedSubCounts[label] = missedSubCounts.GetValueOrDefault(label) + 1;
                                }
                            }
                        }
                        catch { }
                    }
                }
            }

            long avgTime = reviewCount > 0 ? totalTimeMs / reviewCount : 0;
            var topDistractors = distractorCounts
                .OrderByDescending(kv => kv.Value)
                .ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Take(3)
                .Select(kv => kv.Value > 1 ? $"{kv.Key} ({kv.Value}x)" : kv.Key)
                .ToList();
            var topMissedSubs = missedSubCounts
                .OrderByDescending(kv => kv.Value)
                .ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Take(5)
                .Select(kv => kv.Value > 1 ? $"{kv.Key} ({kv.Value}x)" : kv.Key)
                .ToList();

            results.Add(new WeakCardDiagnosticDto(
                card.WorkspaceId,
                card.QuestionId,
                card.RefKey,
                card.ComponentId,
                card.TopicTitle,
                card.QuestionKind,
                card.Lapses,
                card.Reps,
                card.IntervalDays,
                card.Multiplier,
                card.IsLeech,
                card.NextDueAtUtc,
                avgTime,
                reviewCount,
                topDistractors,
                topMissedSubs));
        }

        return results;
    }

    private static (int CurrentStreak, int BestStreak) ComputeStreaks(SortedSet<DateOnly> dates, DateOnly today)
    {
        if (dates.Count == 0)
            return (0, 0);

        int best = 0;
        int run = 0;
        DateOnly? prev = null;
        foreach (var d in dates)
        {
            if (prev is { } p && d == p.AddDays(1))
                run++;
            else
                run = 1;
            if (run > best) best = run;
            prev = d;
        }

        int current = 0;
        var cursor = dates.Contains(today) ? today : today.AddDays(-1);
        while (dates.Contains(cursor))
        {
            current++;
            cursor = cursor.AddDays(-1);
        }

        return (current, best);
    }

    private async Task EnsureInitializedAsync(CancellationToken cancellationToken)
    {
        if (_initialized && File.Exists(ReviewScheduleDbPath))
            return;

        await _initLock.WaitAsync(cancellationToken);
        try
        {
            if (_initialized && File.Exists(ReviewScheduleDbPath))
                return;

            Directory.CreateDirectory(options.AppDataDirectory);
            await using var conn = OpenConnection();
            await conn.OpenAsync(cancellationToken);
            await ConfigurePragmasAsync(conn, cancellationToken);

            long existingVersion = 0;
            await using (var verCmd = conn.CreateCommand())
            {
                verCmd.CommandText = "PRAGMA user_version;";
                existingVersion = Convert.ToInt64(await verCmd.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
            }

            if (existingVersion != CurrentSchemaVersion)
            {
                await using var recreateCmd = conn.CreateCommand();
                recreateCmd.CommandText = $"""
                    DROP TABLE IF EXISTS IngestedReports;
                    DROP TABLE IF EXISTS ReviewCards;
                    DROP TABLE IF EXISTS ReviewLog;
                    DROP TABLE IF EXISTS ReviewFeedback;
                    DROP TABLE IF EXISTS ExamTargets;

                    CREATE TABLE IngestedReports (
                        WorkspaceId TEXT NOT NULL,
                        CompletedAtUtc TEXT NOT NULL,
                        SessionMode TEXT NOT NULL DEFAULT 'standard',
                        IngestedAtUtc TEXT NOT NULL,
                        GradedAccuracyPercent REAL NOT NULL DEFAULT 0,
                        TotalDurationMs INTEGER NOT NULL DEFAULT 0,
                        Title TEXT NULL,
                        GradedTotal INTEGER NOT NULL DEFAULT 0,
                        GradedCorrectFirstTry INTEGER NOT NULL DEFAULT 0,
                        GradedCorrectFinal INTEGER NOT NULL DEFAULT 0,
                        FlashcardTotal INTEGER NOT NULL DEFAULT 0,
                        WeakItemCount INTEGER NOT NULL DEFAULT 0,
                        Subject TEXT NULL,
                        Topic TEXT NULL,
                        PRIMARY KEY (WorkspaceId, CompletedAtUtc)
                    );

                    CREATE TABLE ReviewCards (
                        WorkspaceId TEXT NOT NULL,
                        QuestionId TEXT NOT NULL,
                        RefKey TEXT NULL,
                        ComponentId TEXT NULL,
                        TopicTitle TEXT NULL,
                        Subject TEXT NULL,
                        Topic TEXT NULL,
                        QuestionKind TEXT NOT NULL,
                        IntervalDays REAL NOT NULL,
                        Multiplier REAL NOT NULL,
                        Reps INTEGER NOT NULL,
                        Lapses INTEGER NOT NULL,
                        IsLeech INTEGER NOT NULL DEFAULT 0,
                        LastReviewedAtUtc TEXT NULL,
                        NextDueAtUtc TEXT NOT NULL,
                        LastOutcome TEXT NULL,
                        Phase INTEGER NOT NULL DEFAULT 0,
                        Stability REAL NULL,
                        Difficulty REAL NULL,
                        ElapsedDays REAL NOT NULL DEFAULT 0,
                        ScheduledDays REAL NOT NULL DEFAULT 0,
                        SchedulerId TEXT NOT NULL DEFAULT 'dynamic-multiplier-v1',
                        SchedulerParamsJson TEXT NULL,
                        PRIMARY KEY (WorkspaceId, QuestionId)
                    );
                    CREATE INDEX IX_ReviewCards_NextDueAtUtc ON ReviewCards(NextDueAtUtc);
                    CREATE INDEX IX_ReviewCards_WorkspaceId ON ReviewCards(WorkspaceId);
                    CREATE INDEX IX_ReviewCards_WorkspaceRefKey ON ReviewCards(WorkspaceId, RefKey);
                    CREATE INDEX IX_ReviewCards_WorkspaceComponent ON ReviewCards(WorkspaceId, ComponentId);
                    CREATE INDEX IX_ReviewCards_Taxonomy ON ReviewCards(Subject, Topic);
                    CREATE INDEX IX_ReviewCards_IsLeech ON ReviewCards(IsLeech);

                    CREATE TABLE ReviewLog (
                        Id INTEGER PRIMARY KEY AUTOINCREMENT,
                        WorkspaceId TEXT NOT NULL,
                        QuestionId TEXT NOT NULL,
                        RefKey TEXT NULL,
                        QuestionKind TEXT NOT NULL,
                        Outcome TEXT NOT NULL,
                        SessionMode TEXT NOT NULL DEFAULT 'standard',
                        ReviewedAtUtc TEXT NOT NULL,
                        PreviousIntervalDays REAL NOT NULL,
                        NewIntervalDays REAL NOT NULL,
                        PreviousMultiplier REAL NOT NULL,
                        NewMultiplier REAL NOT NULL,
                        TimeSpentMs INTEGER NOT NULL,
                        SelectedDistractorsJson TEXT NULL,
                        MissedSubItemsJson TEXT NULL,
                        SourceSessionWorkspaceId TEXT NULL,
                        StateBefore INTEGER NOT NULL DEFAULT 0,
                        StateAfter INTEGER NOT NULL DEFAULT 2,
                        ElapsedDays REAL NOT NULL DEFAULT 0,
                        ScheduledDays REAL NOT NULL DEFAULT 0,
                        IsSameDayReview INTEGER NOT NULL DEFAULT 0,
                        RatingSource TEXT NOT NULL DEFAULT 'auto',
                        UserResponse TEXT NULL,
                        ModelAnswerRevealed INTEGER NULL,
                        RevealCount INTEGER NULL,
                        AttachmentsJson TEXT NULL
                    );
                    CREATE INDEX IX_ReviewLog_Card ON ReviewLog(WorkspaceId, QuestionId);
                    CREATE INDEX IX_ReviewLog_ReviewedAtUtc ON ReviewLog(ReviewedAtUtc);

                    CREATE TABLE ReviewFeedback (
                        FeedbackId TEXT PRIMARY KEY,
                        WorkspaceId TEXT NOT NULL,
                        QuestionId TEXT NOT NULL,
                        RefKey TEXT NULL,
                        ReviewLogId INTEGER NULL,
                        CreatedAtUtc TEXT NOT NULL,
                        Source TEXT NOT NULL DEFAULT 'ai-agent',
                        SuggestedOutcome TEXT NULL,
                        ScorePercent REAL NULL,
                        MatchedKeyPointsJson TEXT NULL,
                        MissedKeyPointsJson TEXT NULL,
                        CritiqueMarkdown TEXT NOT NULL,
                        RecommendedAction TEXT NULL
                    );
                    CREATE INDEX IX_ReviewFeedback_Card ON ReviewFeedback(WorkspaceId, QuestionId, CreatedAtUtc);

                    CREATE TABLE ExamTargets (
                        WorkspaceId TEXT PRIMARY KEY,
                        ExamName TEXT NOT NULL,
                        TargetDateUtc TEXT NOT NULL,
                        DailyCap INTEGER NOT NULL DEFAULT 40,
                        UpdatedAtUtc TEXT NOT NULL
                    );

                    PRAGMA user_version = {CurrentSchemaVersion};
                    """;
                await recreateCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            _initialized = true;
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is 11 or 26)
        {
            throw new StorageCorruptionException(
                ReviewScheduleDbPath,
                $"Review schedule database '{ReviewScheduleDbPath}' is corrupted or not a valid SQLite database: {ex.Message}",
                ex);
        }
        finally
        {
            _initLock.Release();
        }
    }

    private async Task<SqliteConnection> OpenConfiguredConnectionAsync(CancellationToken ct)
    {
        var conn = OpenConnection();
        try
        {
            await conn.OpenAsync(ct);
            await ConfigurePragmasAsync(conn, ct);
            return conn;
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is 11 or 26)
        {
            await conn.DisposeAsync();
            throw new StorageCorruptionException(
                ReviewScheduleDbPath,
                $"Review schedule database '{ReviewScheduleDbPath}' is corrupted or not a valid SQLite database: {ex.Message}",
                ex);
        }
        catch
        {
            await conn.DisposeAsync();
            throw;
        }
    }

    private SqliteConnection OpenConnection() =>
        new($"Data Source={ReviewScheduleDbPath};Pooling=False");

    private static async Task ConfigurePragmasAsync(SqliteConnection conn, CancellationToken ct)
    {
        await using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA journal_mode = WAL; PRAGMA busy_timeout = 5000;";
        await pragma.ExecuteNonQueryAsync(ct);
    }

    private static DateTimeOffset ParseUtc(string raw)
    {
        if (DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
            return parsed;

        throw new StorageCorruptionException(
            "review_schedule.db",
            $"Corrupted timestamp '{raw}' in review_schedule.db.");
    }

    private static ReviewCardState ReadCard(SqliteDataReader reader)
    {
        var wsId = reader.GetString(0);
        var qId = reader.GetString(1);
        var qKind = reader.GetString(2);
        var intervalDays = reader.GetDouble(3);
        var multiplier = reader.GetDouble(4);
        var reps = reader.GetInt32(5);
        var lapses = reader.GetInt32(6);
        DateTimeOffset? lastReviewed = reader.IsDBNull(7) ? null : ParseUtc(reader.GetString(7));
        var nextDue = ParseUtc(reader.GetString(8));
        ReviewOutcome? lastOutcome = !reader.IsDBNull(9) && Enum.TryParse<ReviewOutcome>(reader.GetString(9), ignoreCase: true, out var parsed)
            ? parsed
            : null;
        var refKey = reader.IsDBNull(10) ? null : reader.GetString(10);
        var componentId = reader.IsDBNull(11) ? null : reader.GetString(11);
        var topicTitle = reader.IsDBNull(12) ? null : reader.GetString(12);
        bool isLeech = !reader.IsDBNull(13) && reader.GetInt32(13) != 0;
        var subject = reader.FieldCount > 14 && !reader.IsDBNull(14) ? reader.GetString(14) : null;
        var topic = reader.FieldCount > 15 && !reader.IsDBNull(15) ? reader.GetString(15) : null;
        var phase = reader.FieldCount > 16 && !reader.IsDBNull(16) ? (ReviewCardPhase)reader.GetInt32(16) : ReviewCardPhase.New;
        double? stability = reader.FieldCount > 17 && !reader.IsDBNull(17) ? reader.GetDouble(17) : null;
        double? difficulty = reader.FieldCount > 18 && !reader.IsDBNull(18) ? reader.GetDouble(18) : null;
        double elapsedDays = reader.FieldCount > 19 && !reader.IsDBNull(19) ? reader.GetDouble(19) : 0.0;
        double scheduledDays = reader.FieldCount > 20 && !reader.IsDBNull(20) ? reader.GetDouble(20) : intervalDays;
        var schedulerId = reader.FieldCount > 21 && !reader.IsDBNull(21) ? reader.GetString(21) : ReviewCardState.DefaultSchedulerId;
        var schedulerParamsJson = reader.FieldCount > 22 && !reader.IsDBNull(22) ? reader.GetString(22) : null;

        return ReviewCardState.Rehydrate(
            wsId, qId, qKind, intervalDays, multiplier, reps, lapses,
            lastReviewed, nextDue, lastOutcome, refKey, componentId, topicTitle, isLeech, subject, topic,
            phase, stability, difficulty, elapsedDays, scheduledDays, schedulerId, schedulerParamsJson);
    }

    private async Task<IReadOnlyList<ResponseAttachmentDto>?> PersistResponseAttachmentsAsync(
        string workspaceId,
        string questionId,
        IReadOnlyList<ResponseAttachmentDto>? attachments,
        CancellationToken cancellationToken)
    {
        if (attachments is not { Count: > 0 })
            return null;

        const int maxAttachments = 4;
        const int maxDecodedBytes = 4 * 1024 * 1024; // 4 MB safety cap per attachment

        var mediaRoot = Path.GetFullPath(Path.Combine(options.AppDataDirectory, "review_media"));
        var safeWs = SanitizePathSegment(workspaceId);
        var safeQ = SanitizePathSegment(questionId);
        var targetDir = Path.GetFullPath(Path.Combine(mediaRoot, safeWs, safeQ));
        if (!targetDir.StartsWith(mediaRoot, StringComparison.OrdinalIgnoreCase))
            return null;

        var persisted = new List<ResponseAttachmentDto>();
        foreach (var att in attachments.Take(maxAttachments))
        {
            if (att is null) continue;

            if (string.IsNullOrWhiteSpace(att.DataUri))
            {
                if (!string.IsNullOrWhiteSpace(att.RelativePath))
                {
                    persisted.Add(att with { DataUri = null });
                }
                continue;
            }

            if (!TryDecodeImageDataUri(att.DataUri, maxDecodedBytes, out var bytes, out var detectedMime, out var ext))
                continue;

            var shaHex = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            Directory.CreateDirectory(targetDir);
            var fileName = $"{shaHex[..Math.Min(24, shaHex.Length)]}{ext}";
            var fullPath = Path.GetFullPath(Path.Combine(targetDir, fileName));
            if (!fullPath.StartsWith(mediaRoot, StringComparison.OrdinalIgnoreCase))
                continue;

            if (!File.Exists(fullPath))
            {
                await AtomicFileWriter.WriteBytesAsync(fullPath, bytes, cancellationToken: cancellationToken);
            }

            var relPath = Path.Combine("review_media", safeWs, safeQ, fileName).Replace('\\', '/');
            var attachmentId = string.IsNullOrWhiteSpace(att.AttachmentId)
                ? $"att_{shaHex[..12]}"
                : att.AttachmentId.Trim();

            persisted.Add(new ResponseAttachmentDto(
                AttachmentId: attachmentId,
                MimeType: detectedMime,
                Sha256: shaHex,
                WidthPx: att.WidthPx,
                HeightPx: att.HeightPx,
                DataUri: null,
                RelativePath: relPath));
        }

        return persisted.Count > 0 ? persisted : null;
    }

    private static bool TryDecodeImageDataUri(
        string dataUri,
        int maxBytes,
        out byte[] bytes,
        out string mimeType,
        out string extension)
    {
        bytes = [];
        mimeType = "image/jpeg";
        extension = ".jpg";

        var commaIdx = dataUri.IndexOf(',');
        if (commaIdx <= 0 || !dataUri.AsSpan(0, commaIdx).Contains(";base64", StringComparison.OrdinalIgnoreCase))
            return false;

        var b64Span = dataUri.AsSpan(commaIdx + 1).Trim();
        if (b64Span.IsEmpty || b64Span.Length > (maxBytes * 4 / 3) + 16)
            return false;

        try
        {
            bytes = Convert.FromBase64String(b64Span.ToString());
        }
        catch (FormatException)
        {
            return false;
        }

        if (bytes.Length < 12 || bytes.Length > maxBytes)
            return false;

        // Magic-byte verification: JPEG (FF D8 FF), PNG (89 50 4E 47 0D 0A 1A 0A), WebP (RIFF....WEBP)
        if (bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
        {
            mimeType = "image/jpeg";
            extension = ".jpg";
            return true;
        }
        if (bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47 &&
            bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A)
        {
            mimeType = "image/png";
            extension = ".png";
            return true;
        }
        if (bytes[0] == (byte)'R' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'F' &&
            bytes[8] == (byte)'W' && bytes[9] == (byte)'E' && bytes[10] == (byte)'B' && bytes[11] == (byte)'P')
        {
            mimeType = "image/webp";
            extension = ".webp";
            return true;
        }

        return false;
    }

    private static string SanitizePathSegment(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "default";

        var chars = raw.Trim().Select(c => char.IsLetterOrDigit(c) || c is '.' or '_' or '-' ? c : '_').ToArray();
        var cleaned = new string(chars).Trim('.');
        if (string.IsNullOrWhiteSpace(cleaned))
            return "default";
        return cleaned.Length > 64 ? cleaned[..64] : cleaned;
    }
}
