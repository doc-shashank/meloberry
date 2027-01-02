using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Meloberry.Domain.Analytics;
using Meloberry.Domain.Analytics.SpacedRepetition;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Analytics;

public sealed class RecordAnalysisToScheduleHandler(
    IReviewScheduleStore store,
    IReviewScheduler scheduler,
    IQuestionKindCatalog questionKindCatalog,
    IStudySidecarObserver? sidecarObserver = null)
{
    public async Task<Result<RecordAnalysisToScheduleResponse>> HandleAsync(
        RecordAnalysisToScheduleCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.Report is null || string.IsNullOrWhiteSpace(command.Report.WorkspaceId))
            return new Error("Review.InvalidReport", "Session analysis report with a valid workspaceId is required.", ErrorType.Validation);

        var report = command.Report;
        var reportWorkspaceId = report.WorkspaceId.Trim();
        var completedKey = !string.IsNullOrWhiteSpace(report.CompletedAtUtc)
            ? report.CompletedAtUtc.Trim()
            : command.ReviewedAtUtcOverride is { } overrideTs
                ? overrideTs.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)
                : ComputeDeterministicReportDedupKey(reportWorkspaceId, report);
        var sessionMode = SessionModes.Normalize(report.SessionMode);
        bool modifySchedule = !string.Equals(sessionMode, SessionModes.Cram, StringComparison.Ordinal) || command.UpdateScheduleOnCram;
        int leechThreshold = Math.Max(1, command.LeechThreshold);

        if (await store.HasIngestedReportAsync(reportWorkspaceId, completedKey, cancellationToken))
        {
            return new RecordAnalysisToScheduleResponse(
                reportWorkspaceId,
                completedKey,
                AlreadyIngested: true,
                CardsUpdated: 0,
                SlidesSkipped: report.Slides?.Count ?? 0,
                ReconciledRefKeys: 0,
                ScheduleModified: false);
        }

        DateTimeOffset reviewedAtUtc;
        if (command.ReviewedAtUtcOverride is { } overrideUtc)
        {
            reviewedAtUtc = overrideUtc.ToUniversalTime();
        }
        else if (!DateTimeOffset.TryParse(completedKey, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out reviewedAtUtc))
        {
            reviewedAtUtc = DateTimeOffset.UtcNow;
        }

        var inBatchStates = new Dictionary<(string WorkspaceId, string QuestionId), ReviewCardState>();
        var seenSlideTargets = new HashSet<(string WorkspaceId, string QuestionId)>();
        var cardUpserts = new List<ReviewCardState>();
        var logEntries = new List<ReviewLogEntry>();
        var rekeyedCards = new List<RekeyedCardReference>();
        var rekeyedOldIds = new HashSet<(string WorkspaceId, string OldQuestionId)>();
        int skipped = 0;

        foreach (var slide in report.Slides ?? [])
        {
            if (slide is null)
            {
                skipped++;
                continue;
            }

            var mapped = SlideOutcomeMapper.MapOutcomeWithSource(slide, questionKindCatalog);
            if (mapped is null)
            {
                skipped++;
                continue;
            }
            var outcome = mapped.Outcome;
            var ratingSource = mapped.RatingSource;

            var (targetWsId, targetQId, targetRefKey) = SlideOutcomeMapper.ResolveCardTarget(reportWorkspaceId, slide);
            if (string.IsNullOrWhiteSpace(targetWsId) || string.IsNullOrWhiteSpace(targetQId))
            {
                skipped++;
                continue;
            }

            var key = (targetWsId, targetQId);
            if (!seenSlideTargets.Add(key))
            {
                skipped++;
                continue;
            }

            if (!inBatchStates.TryGetValue(key, out var existing))
            {
                existing = await store.GetCardAsync(targetWsId, targetQId, cancellationToken);
                if (existing is null && !string.IsNullOrWhiteSpace(targetRefKey))
                {
                    var byRef = await store.GetCardByRefKeyAsync(targetWsId, targetRefKey, cancellationToken);
                    if (byRef is not null)
                    {
                        existing = byRef;
                        if (modifySchedule &&
                            !string.Equals(byRef.QuestionId, targetQId, StringComparison.Ordinal) &&
                            rekeyedOldIds.Add((targetWsId, byRef.QuestionId)))
                        {
                            rekeyedCards.Add(new RekeyedCardReference(targetWsId, byRef.QuestionId, targetQId));
                        }
                    }
                }
            }

            var missedSubItems = slide.SubItemResults is { Count: > 0 }
                ? slide.SubItemResults.Where(s => s is not null && !s.Passed).ToList()
                : null;
            var distractors = slide.SelectedDistractors is { Count: > 0 }
                ? slide.SelectedDistractors.Where(d => !string.IsNullOrWhiteSpace(d)).Select(d => d.Trim()).ToList()
                : null;

            var trimmedResponse = string.IsNullOrWhiteSpace(slide.UserResponse) ? null : slide.UserResponse.Trim();

            if (!modifySchedule)
            {
                double prevInterval = existing?.IntervalDays ?? 0.0;
                double prevMultiplier = existing?.Multiplier ?? ReviewCardState.DefaultMultiplier;
                var phase = existing?.Phase ?? ReviewCardPhase.New;
                double elapsedDays = existing?.LastReviewedAtUtc is { } lastRev
                    ? Math.Max(0.0, Math.Round((reviewedAtUtc - lastRev).TotalDays, 4, MidpointRounding.AwayFromZero))
                    : 0.0;
                bool isSameDay = existing?.LastReviewedAtUtc is { } lastRev2 &&
                    elapsedDays < 1.0 &&
                    lastRev2.UtcDateTime.Date == reviewedAtUtc.UtcDateTime.Date;
                logEntries.Add(new ReviewLogEntry(
                    targetWsId,
                    targetQId,
                    SlideOutcomeMapper.NormalizeQuestionKind(slide.Kind),
                    outcome,
                    reviewedAtUtc,
                    prevInterval,
                    prevInterval,
                    prevMultiplier,
                    prevMultiplier,
                    Math.Max(0, slide.ActiveTimeSpentMs),
                    SourceSessionWorkspaceId: reportWorkspaceId,
                    RefKey: targetRefKey ?? existing?.RefKey,
                    SessionMode: sessionMode,
                    SelectedDistractors: distractors is { Count: > 0 } ? distractors : null,
                    MissedSubItems: missedSubItems is { Count: > 0 } ? missedSubItems : null,
                    StateBefore: phase,
                    StateAfter: phase,
                    ElapsedDays: elapsedDays,
                    ScheduledDays: prevInterval,
                    IsSameDayReview: isSameDay,
                    RatingSource: ratingSource,
                    UserResponse: trimmedResponse,
                    ModelAnswerRevealed: slide.ModelAnswerRevealed,
                    RevealCount: slide.RevealCount,
                    UserResponseAttachments: slide.UserResponseAttachments is { Count: > 0 } ? slide.UserResponseAttachments : null));
                continue;
            }

            var scheduled = scheduler.Schedule(new ReviewScheduleRequest(
                CurrentState: existing,
                WorkspaceId: targetWsId,
                QuestionId: targetQId,
                QuestionKind: slide.Kind,
                Outcome: outcome,
                ReviewedAtUtc: reviewedAtUtc,
                TimeSpentMs: slide.ActiveTimeSpentMs,
                SourceSessionWorkspaceId: reportWorkspaceId,
                RefKey: targetRefKey,
                ComponentId: slide.ComponentId,
                TopicTitle: slide.TopicTitle,
                SessionMode: sessionMode,
                SelectedDistractors: distractors,
                MissedSubItems: missedSubItems,
                LeechThreshold: leechThreshold,
                Subject: report.Subject,
                Topic: report.Topic,
                RatingSource: ratingSource,
                UserResponse: trimmedResponse,
                ModelAnswerRevealed: slide.ModelAnswerRevealed,
                RevealCount: slide.RevealCount,
                UserResponseAttachments: slide.UserResponseAttachments is { Count: > 0 } ? slide.UserResponseAttachments : null));

            inBatchStates[key] = scheduled.UpdatedState;
            cardUpserts.Add(scheduled.UpdatedState);
            logEntries.Add(scheduled.LogEntry);
        }

        var canonicalWeakCount = report.WeakItemIds is { Count: > 0 }
            ? report.WeakItemIds.Count
            : report.ComputeCanonicalWeakItemIds(questionKindCatalog).Count;

        var reportRecord = new IngestedReportRecord(
            WorkspaceId: reportWorkspaceId,
            CompletedAtUtc: completedKey,
            SessionMode: sessionMode,
            IngestedAtUtc: DateTimeOffset.UtcNow,
            GradedAccuracyPercent: report.Summary?.GradedAccuracyPercent ?? 0.0,
            TotalDurationMs: Math.Max(0, report.TotalDurationMs),
            Title: report.Title,
            GradedTotal: report.Summary?.GradedTotal ?? 0,
            GradedCorrectFirstTry: report.Summary?.GradedCorrectFirstTry ?? 0,
            GradedCorrectFinal: report.Summary?.GradedCorrectFinal ?? 0,
            FlashcardTotal: report.Summary?.FlashcardTotal ?? 0,
            WeakItemCount: canonicalWeakCount,
            Subject: report.Subject,
            Topic: report.Topic);

        bool committed = await store.RecordReportIngestionAtomicAsync(
            reportRecord,
            cardUpserts,
            logEntries,
            rekeyedCards.Count > 0 ? rekeyedCards : null,
            cancellationToken);

        if (committed && sidecarObserver is not null)
        {
            var affectedWs = new HashSet<string>(StringComparer.Ordinal) { reportWorkspaceId };
            foreach (var l in logEntries)
            {
                if (!string.IsNullOrWhiteSpace(l.WorkspaceId))
                    affectedWs.Add(l.WorkspaceId);
            }
            try
            {
                await sidecarObserver.OnAnalysisRecordedAsync(report, affectedWs, cancellationToken);
            }
            catch
            {
                // Sidecar telemetry projection is best-effort and must not fail schedule ingestion.
            }
        }

        return new RecordAnalysisToScheduleResponse(
            reportWorkspaceId,
            completedKey,
            AlreadyIngested: !committed,
            CardsUpdated: committed ? cardUpserts.Count : 0,
            SlidesSkipped: committed ? skipped : (report.Slides?.Count ?? 0),
            ReconciledRefKeys: committed ? rekeyedCards.Count : 0,
            ScheduleModified: committed && modifySchedule && cardUpserts.Count > 0);
    }

    private static string ComputeDeterministicReportDedupKey(string workspaceId, SessionAnalysisReport report)
    {
        var canonical = JsonSerializer.Serialize(new
        {
            workspaceId,
            title = report.Title,
            startedAtUtc = report.StartedAtUtc,
            totalDurationMs = report.TotalDurationMs,
            idlePausedMs = report.IdlePausedMs,
            sessionMode = SessionModes.Normalize(report.SessionMode),
            summary = report.Summary,
            slides = report.Slides
        });
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return "hash:" + Convert.ToHexStringLower(hash);
    }
}

public sealed class GetDueReviewQueueHandler(
    IReviewScheduleStore store,
    IQuestionKindCatalog questionKindCatalog)
{
    public async Task<Result<ReviewQueueStatusResponse>> HandleAsync(
        GetDueReviewQueueQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Limit < 1 || query.Limit > 500)
            return new Error("Review.InvalidLimit", $"Review limit must be between 1 and 500 (received {query.Limit}).", ErrorType.Validation);

        string? normalizedKind = null;
        if (!string.IsNullOrWhiteSpace(query.QuestionKind))
        {
            normalizedKind = query.QuestionKind.Trim().ToLowerInvariant();
            if (!SlideOutcomeMapper.IsQuestionKind(normalizedKind, questionKindCatalog))
                return new Error("Review.InvalidKind", $"Unsupported review question kind '{query.QuestionKind}'.", ErrorType.Validation);
        }

        var asOf = (query.AsOfUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var workspaceFilter = string.IsNullOrWhiteSpace(query.WorkspaceId) ? null : query.WorkspaceId.Trim();

        var page = await store.QueryDueCardsAsync(
            asOf,
            query.Limit,
            workspaceFilter,
            normalizedKind,
            query.LeechesOnly,
            query.WorkspaceIdsFilter,
            cancellationToken);

        var duePage = page.DueCards
            .Select(c => new DueReviewCardDto(
                c.WorkspaceId,
                c.QuestionId,
                c.QuestionKind,
                c.IntervalDays,
                c.Multiplier,
                c.Reps,
                c.Lapses,
                c.LastReviewedAtUtc,
                c.NextDueAtUtc,
                c.LastOutcome?.ToString(),
                IsDue: true,
                RefKey: c.RefKey,
                ComponentId: c.ComponentId,
                TopicTitle: c.TopicTitle,
                IsLeech: c.IsLeech,
                Subject: c.Subject,
                Topic: c.Topic))
            .ToList();

        return new ReviewQueueStatusResponse(
            TotalTrackedCards: page.TotalTrackedCards,
            DueCount: page.DueCount,
            NextDueAtUtc: page.NextDueAtUtc,
            DueCards: duePage,
            LeechCount: page.LeechCount);
    }
}

public sealed class RecordReviewFeedbackHandler(IReviewScheduleStore store)
{
    public async Task<Result<ReviewFeedbackRecord>> HandleAsync(
        RecordReviewFeedbackCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (string.IsNullOrWhiteSpace(command.WorkspaceId))
            return new Error("Review.InvalidWorkspaceId", "Workspace ID is required for review feedback.", ErrorType.Validation);
        if (string.IsNullOrWhiteSpace(command.QuestionId))
            return new Error("Review.InvalidQuestionId", "Question ID is required for review feedback.", ErrorType.Validation);
        if (string.IsNullOrWhiteSpace(command.CritiqueMarkdown))
            return new Error("Review.EmptyFeedback", "Feedback requires non-empty critiqueMarkdown.", ErrorType.Validation);
        if (command.ScorePercent is { } score && (!double.IsFinite(score) || score < 0.0 || score > 100.0))
            return new Error("Review.InvalidScore", "scorePercent must be between 0 and 100.", ErrorType.Validation);

        var matched = command.MatchedKeyPoints?
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Select(k => k.Trim())
            .ToList();
        var missed = command.MissedKeyPoints?
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Select(k => k.Trim())
            .ToList();

        var record = new ReviewFeedbackRecord(
            FeedbackId: "fb_" + Guid.NewGuid().ToString("N")[..12],
            WorkspaceId: command.WorkspaceId.Trim(),
            QuestionId: command.QuestionId.Trim(),
            RefKey: string.IsNullOrWhiteSpace(command.RefKey) ? null : command.RefKey.Trim().ToLowerInvariant(),
            ReviewLogId: command.ReviewLogId,
            CreatedAtUtc: DateTimeOffset.UtcNow,
            Source: string.IsNullOrWhiteSpace(command.Source) ? "ai-agent" : command.Source.Trim(),
            SuggestedOutcome: command.SuggestedOutcome,
            ScorePercent: command.ScorePercent,
            MatchedKeyPoints: matched is { Count: > 0 } ? matched : null,
            MissedKeyPoints: missed is { Count: > 0 } ? missed : null,
            CritiqueMarkdown: command.CritiqueMarkdown.Trim(),
            RecommendedAction: string.IsNullOrWhiteSpace(command.RecommendedAction) ? null : command.RecommendedAction.Trim());

        await store.AddFeedbackAsync(record, cancellationToken);
        return record;
    }
}

public sealed class ListReviewFeedbackHandler(IReviewScheduleStore store)
{
    public async Task<Result<IReadOnlyList<ReviewFeedbackRecord>>> HandleAsync(
        ListReviewFeedbackQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        int limit = Math.Clamp(query.Limit, 1, 200);
        var items = await store.GetFeedbackAsync(
            string.IsNullOrWhiteSpace(query.WorkspaceId) ? null : query.WorkspaceId.Trim(),
            string.IsNullOrWhiteSpace(query.QuestionId) ? null : query.QuestionId.Trim(),
            limit,
            cancellationToken);
        return Result<IReadOnlyList<ReviewFeedbackRecord>>.Success(items);
    }
}
