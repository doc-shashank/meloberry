using System.Globalization;
using Meloberry.Application.Analytics;
using Meloberry.Domain.Analytics.SpacedRepetition;
using Meloberry.Infrastructure.Kernel;
using Microsoft.Data.Sqlite;

namespace Meloberry.Infrastructure.Analytics;

public sealed class SqliteReviewScheduleStore(MeloberryStorageOptions options) : IReviewScheduleStore
{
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
        cmd.CommandText = """
            SELECT WorkspaceId, QuestionId, QuestionKind, IntervalDays, Multiplier, Reps, Lapses, LastReviewedAtUtc, NextDueAtUtc, LastOutcome
            FROM ReviewCards
            WHERE WorkspaceId = $wsId AND QuestionId = $qId
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$wsId", workspaceId);
        cmd.Parameters.AddWithValue("$qId", questionId);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadCard(reader) : null;
    }

    public async Task<IReadOnlyList<ReviewCardState>> GetAllCardsAsync(
        string? workspaceIdFilter = null,
        string? questionKindFilter = null,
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

        var where = clauses.Count > 0 ? $"WHERE {string.Join(" AND ", clauses)}" : string.Empty;
        cmd.CommandText = $"""
            SELECT WorkspaceId, QuestionId, QuestionKind, IntervalDays, Multiplier, Reps, Lapses, LastReviewedAtUtc, NextDueAtUtc, LastOutcome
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
        string reportWorkspaceId,
        string completedAtUtc,
        DateTimeOffset ingestedAtUtc,
        IReadOnlyList<ReviewScheduleResult> updates,
        CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);
        await using var conn = await OpenConfiguredConnectionAsync(cancellationToken);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(cancellationToken);

        await using (var dedupCmd = conn.CreateCommand())
        {
            dedupCmd.Transaction = tx;
            dedupCmd.CommandText = """
                INSERT OR IGNORE INTO IngestedReports (WorkspaceId, CompletedAtUtc, IngestedAtUtc)
                VALUES ($wsId, $completedAtUtc, $ingestedAtUtc);
                """;
            dedupCmd.Parameters.AddWithValue("$wsId", reportWorkspaceId);
            dedupCmd.Parameters.AddWithValue("$completedAtUtc", completedAtUtc);
            dedupCmd.Parameters.AddWithValue("$ingestedAtUtc", ingestedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            int inserted = await dedupCmd.ExecuteNonQueryAsync(cancellationToken);
            if (inserted == 0)
            {
                await tx.RollbackAsync(cancellationToken);
                return false;
            }
        }

        foreach (var item in updates)
        {
            var card = item.UpdatedState;
            await using (var upsertCmd = conn.CreateCommand())
            {
                upsertCmd.Transaction = tx;
                upsertCmd.CommandText = """
                    INSERT INTO ReviewCards (
                        WorkspaceId, QuestionId, QuestionKind, IntervalDays, Multiplier, Reps, Lapses, LastReviewedAtUtc, NextDueAtUtc, LastOutcome
                    )
                    VALUES (
                        $wsId, $qId, $qKind, $intervalDays, $multiplier, $reps, $lapses, $lastReviewed, $nextDue, $lastOutcome
                    )
                    ON CONFLICT(WorkspaceId, QuestionId) DO UPDATE SET
                        QuestionKind = excluded.QuestionKind,
                        IntervalDays = excluded.IntervalDays,
                        Multiplier = excluded.Multiplier,
                        Reps = excluded.Reps,
                        Lapses = excluded.Lapses,
                        LastReviewedAtUtc = excluded.LastReviewedAtUtc,
                        NextDueAtUtc = excluded.NextDueAtUtc,
                        LastOutcome = excluded.LastOutcome;
                    """;
                upsertCmd.Parameters.AddWithValue("$wsId", card.WorkspaceId);
                upsertCmd.Parameters.AddWithValue("$qId", card.QuestionId);
                upsertCmd.Parameters.AddWithValue("$qKind", card.QuestionKind);
                upsertCmd.Parameters.AddWithValue("$intervalDays", card.IntervalDays);
                upsertCmd.Parameters.AddWithValue("$multiplier", card.Multiplier);
                upsertCmd.Parameters.AddWithValue("$reps", card.Reps);
                upsertCmd.Parameters.AddWithValue("$lapses", card.Lapses);
                upsertCmd.Parameters.AddWithValue("$lastReviewed",
                    card.LastReviewedAtUtc.HasValue
                        ? card.LastReviewedAtUtc.Value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)
                        : DBNull.Value);
                upsertCmd.Parameters.AddWithValue("$nextDue", card.NextDueAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
                upsertCmd.Parameters.AddWithValue("$lastOutcome", card.LastOutcome.HasValue ? card.LastOutcome.Value.ToString() : DBNull.Value);
                await upsertCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            var log = item.LogEntry;
            await using (var logCmd = conn.CreateCommand())
            {
                logCmd.Transaction = tx;
                logCmd.CommandText = """
                    INSERT INTO ReviewLog (
                        WorkspaceId, QuestionId, QuestionKind, Outcome, ReviewedAtUtc,
                        PreviousIntervalDays, NewIntervalDays, NewMultiplier, TimeSpentMs, SourceSessionWorkspaceId
                    )
                    VALUES (
                        $wsId, $qId, $qKind, $outcome, $reviewedAt,
                        $prevInterval, $newInterval, $newMultiplier, $timeSpentMs, $sourceSessionWsId
                    );
                    """;
                logCmd.Parameters.AddWithValue("$wsId", log.WorkspaceId);
                logCmd.Parameters.AddWithValue("$qId", log.QuestionId);
                logCmd.Parameters.AddWithValue("$qKind", log.QuestionKind);
                logCmd.Parameters.AddWithValue("$outcome", log.Outcome.ToString());
                logCmd.Parameters.AddWithValue("$reviewedAt", log.ReviewedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
                logCmd.Parameters.AddWithValue("$prevInterval", log.PreviousIntervalDays);
                logCmd.Parameters.AddWithValue("$newInterval", log.NewIntervalDays);
                logCmd.Parameters.AddWithValue("$newMultiplier", log.NewMultiplier);
                logCmd.Parameters.AddWithValue("$timeSpentMs", log.TimeSpentMs);
                logCmd.Parameters.AddWithValue("$sourceSessionWsId",
                    string.IsNullOrWhiteSpace(log.SourceSessionWorkspaceId) ? DBNull.Value : log.SourceSessionWorkspaceId);
                await logCmd.ExecuteNonQueryAsync(cancellationToken);
            }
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
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM ReviewCards WHERE WorkspaceId = $wsId AND QuestionId = $qId;";
            cmd.Parameters.AddWithValue("$wsId", wsId);
            cmd.Parameters.AddWithValue("$qId", qId);
            removed += await cmd.ExecuteNonQueryAsync(cancellationToken);
        }

        await tx.CommitAsync(cancellationToken);
        return removed;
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

            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS IngestedReports (
                    WorkspaceId TEXT NOT NULL,
                    CompletedAtUtc TEXT NOT NULL,
                    IngestedAtUtc TEXT NOT NULL,
                    PRIMARY KEY (WorkspaceId, CompletedAtUtc)
                );
                CREATE TABLE IF NOT EXISTS ReviewCards (
                    WorkspaceId TEXT NOT NULL,
                    QuestionId TEXT NOT NULL,
                    QuestionKind TEXT NOT NULL,
                    IntervalDays REAL NOT NULL,
                    Multiplier REAL NOT NULL,
                    Reps INTEGER NOT NULL,
                    Lapses INTEGER NOT NULL,
                    LastReviewedAtUtc TEXT NULL,
                    NextDueAtUtc TEXT NOT NULL,
                    LastOutcome TEXT NULL,
                    PRIMARY KEY (WorkspaceId, QuestionId)
                );
                CREATE INDEX IF NOT EXISTS IX_ReviewCards_NextDueAtUtc ON ReviewCards(NextDueAtUtc);
                CREATE INDEX IF NOT EXISTS IX_ReviewCards_WorkspaceId ON ReviewCards(WorkspaceId);
                CREATE TABLE IF NOT EXISTS ReviewLog (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    WorkspaceId TEXT NOT NULL,
                    QuestionId TEXT NOT NULL,
                    QuestionKind TEXT NOT NULL,
                    Outcome TEXT NOT NULL,
                    ReviewedAtUtc TEXT NOT NULL,
                    PreviousIntervalDays REAL NOT NULL,
                    NewIntervalDays REAL NOT NULL,
                    NewMultiplier REAL NOT NULL,
                    TimeSpentMs INTEGER NOT NULL,
                    SourceSessionWorkspaceId TEXT NULL
                );
                CREATE INDEX IF NOT EXISTS IX_ReviewLog_Card ON ReviewLog(WorkspaceId, QuestionId);
                """;
            await cmd.ExecuteNonQueryAsync(cancellationToken);
            _initialized = true;
        }
        finally
        {
            _initLock.Release();
        }
    }

    private async Task<SqliteConnection> OpenConfiguredConnectionAsync(CancellationToken ct)
    {
        var conn = OpenConnection();
        await conn.OpenAsync(ct);
        await ConfigurePragmasAsync(conn, ct);
        return conn;
    }

    private SqliteConnection OpenConnection() =>
        new($"Data Source={ReviewScheduleDbPath};Pooling=False");

    private static async Task ConfigurePragmasAsync(SqliteConnection conn, CancellationToken ct)
    {
        await using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA journal_mode = WAL; PRAGMA busy_timeout = 5000;";
        await pragma.ExecuteNonQueryAsync(ct);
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
        DateTimeOffset? lastReviewed = reader.IsDBNull(7)
            ? null
            : DateTimeOffset.Parse(reader.GetString(7), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
        var nextDue = DateTimeOffset.Parse(reader.GetString(8), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
        ReviewOutcome? lastOutcome = !reader.IsDBNull(9) && Enum.TryParse<ReviewOutcome>(reader.GetString(9), ignoreCase: true, out var parsed)
            ? parsed
            : null;

        return ReviewCardState.Rehydrate(wsId, qId, qKind, intervalDays, multiplier, reps, lapses, lastReviewed, nextDue, lastOutcome);
    }
}
