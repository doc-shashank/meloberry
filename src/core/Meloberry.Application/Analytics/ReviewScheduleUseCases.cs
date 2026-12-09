using System.Globalization;
using Meloberry.Domain.Analytics.SpacedRepetition;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Analytics;

public sealed class RecordAnalysisToScheduleHandler(
    IReviewScheduleStore store,
    IReviewScheduler scheduler)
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
            : (command.ReviewedAtUtcOverride ?? DateTimeOffset.UtcNow).ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

        if (await store.HasIngestedReportAsync(reportWorkspaceId, completedKey, cancellationToken))
        {
            return new RecordAnalysisToScheduleResponse(
                reportWorkspaceId,
                completedKey,
                AlreadyIngested: true,
                CardsUpdated: 0,
                SlidesSkipped: report.Slides?.Count ?? 0);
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
        var updates = new List<ReviewScheduleResult>();
        int skipped = 0;

        foreach (var slide in report.Slides ?? [])
        {
            if (slide is null)
            {
                skipped++;
                continue;
            }

            var outcome = SlideOutcomeMapper.MapOutcome(slide);
            if (outcome is null)
            {
                skipped++;
                continue;
            }

            var (targetWsId, targetQId) = SlideOutcomeMapper.ResolveCardTarget(reportWorkspaceId, slide);
            if (string.IsNullOrWhiteSpace(targetWsId) || string.IsNullOrWhiteSpace(targetQId))
            {
                skipped++;
                continue;
            }

            var key = (targetWsId, targetQId);
            if (!inBatchStates.TryGetValue(key, out var existing))
            {
                existing = await store.GetCardAsync(targetWsId, targetQId, cancellationToken);
            }

            var scheduled = scheduler.Schedule(
                existing,
                targetWsId,
                targetQId,
                slide.Kind,
                outcome.Value,
                reviewedAtUtc,
                slide.TimeSpentMs,
                sourceSessionWorkspaceId: reportWorkspaceId);

            inBatchStates[key] = scheduled.UpdatedState;
            updates.Add(scheduled);
        }

        bool committed = await store.RecordReportIngestionAtomicAsync(
            reportWorkspaceId,
            completedKey,
            DateTimeOffset.UtcNow,
            updates,
            cancellationToken);

        return new RecordAnalysisToScheduleResponse(
            reportWorkspaceId,
            completedKey,
            AlreadyIngested: !committed,
            CardsUpdated: committed ? updates.Count : 0,
            SlidesSkipped: committed ? skipped : (report.Slides?.Count ?? 0));
    }
}

public sealed class GetDueReviewQueueHandler(IReviewScheduleStore store)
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
            if (!SlideOutcomeMapper.IsQuestionKind(normalizedKind))
                return new Error("Review.InvalidKind", $"Unsupported review question kind '{query.QuestionKind}'.", ErrorType.Validation);
        }

        var asOf = (query.AsOfUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var workspaceFilter = string.IsNullOrWhiteSpace(query.WorkspaceId) ? null : query.WorkspaceId.Trim();

        var allCards = await store.GetAllCardsAsync(workspaceFilter, normalizedKind, cancellationToken);

        var dueAll = allCards
            .Where(c => c.IsDue(asOf))
            .OrderBy(c => c.NextDueAtUtc)
            .ThenByDescending(c => c.Lapses)
            .ThenBy(c => c.WorkspaceId, StringComparer.Ordinal)
            .ThenBy(c => c.QuestionId, StringComparer.Ordinal)
            .ToList();

        DateTimeOffset? nextDue = allCards.Count > 0
            ? allCards.Min(c => c.NextDueAtUtc)
            : null;

        var duePage = dueAll
            .Take(query.Limit)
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
                IsDue: true))
            .ToList();

        return new ReviewQueueStatusResponse(
            TotalTrackedCards: allCards.Count,
            DueCount: dueAll.Count,
            NextDueAtUtc: nextDue,
            DueCards: duePage);
    }
}
