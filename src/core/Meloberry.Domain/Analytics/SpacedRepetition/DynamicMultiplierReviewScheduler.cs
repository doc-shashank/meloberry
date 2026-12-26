namespace Meloberry.Domain.Analytics.SpacedRepetition;

public sealed class DynamicMultiplierReviewScheduler : IReviewScheduler
{
    public const double LapseIntervalDays = 0.25;
    public const double FirstHardIntervalDays = 0.5;
    public const double FirstGoodIntervalDays = 1.0;
    public const double FirstEasyIntervalDays = 3.0;
    public const double MaxIntervalDays = 365.0;

    public ReviewScheduleResult Schedule(
        ReviewCardState? currentState,
        string workspaceId,
        string questionId,
        string questionKind,
        ReviewOutcome outcome,
        DateTimeOffset reviewedAtUtc,
        long timeSpentMs = 0,
        string? sourceSessionWorkspaceId = null,
        string? refKey = null,
        string? componentId = null,
        string? topicTitle = null,
        string sessionMode = SessionModes.Standard,
        IReadOnlyList<string>? selectedDistractors = null,
        IReadOnlyList<SubItemResult>? missedSubItems = null,
        int leechThreshold = ReviewCardState.DefaultLeechThreshold,
        string? subject = null,
        string? topic = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(questionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(questionKind);

        var normalizedKind = SlideOutcomeMapper.NormalizeQuestionKind(questionKind);
        var normalizedMode = SessionModes.Normalize(sessionMode);
        var utc = reviewedAtUtc.ToUniversalTime();
        var state = currentState ?? ReviewCardState.CreateNew(workspaceId, questionId, normalizedKind, utc, refKey, componentId, topicTitle, subject, topic).Value;

        double prevInterval = state.IntervalDays;
        double prevMultiplier = state.Multiplier;
        int prevReps = state.Reps;
        int prevLapses = state.Lapses;

        double newMultiplier;
        double newInterval;
        int newReps;
        int newLapses;

        if (outcome == ReviewOutcome.Again)
        {
            newMultiplier = ClampMultiplier(prevMultiplier * 0.80);
            newInterval = LapseIntervalDays;
            newReps = 0;
            newLapses = prevLapses + 1;
        }
        else if (prevReps == 0)
        {
            newReps = 1;
            newLapses = prevLapses;
            switch (outcome)
            {
                case ReviewOutcome.Hard:
                    newMultiplier = ClampMultiplier(prevMultiplier * 0.92);
                    newInterval = FirstHardIntervalDays;
                    break;
                case ReviewOutcome.Easy:
                    newMultiplier = ClampMultiplier(prevMultiplier * 1.12);
                    newInterval = FirstEasyIntervalDays;
                    break;
                default: // Good
                    newMultiplier = ClampMultiplier(prevMultiplier);
                    newInterval = FirstGoodIntervalDays;
                    break;
            }
        }
        else
        {
            double baseInterval = Math.Max(FirstHardIntervalDays, prevInterval);
            newReps = prevReps + 1;
            newLapses = prevLapses;

            switch (outcome)
            {
                case ReviewOutcome.Hard:
                    newMultiplier = ClampMultiplier(prevMultiplier * 0.90);
                    newInterval = ClampInterval(Math.Max(baseInterval * 1.15, baseInterval + 0.25));
                    break;
                case ReviewOutcome.Easy:
                    newMultiplier = ClampMultiplier(prevMultiplier * 1.10);
                    newInterval = ClampInterval(Math.Max(baseInterval + 2.0, baseInterval * newMultiplier * 1.30));
                    break;
                default: // Good
                    newMultiplier = ClampMultiplier(prevMultiplier + 0.04);
                    newInterval = ClampInterval(Math.Max(baseInterval + 1.0, baseInterval * newMultiplier));
                    break;
            }
        }

        var nextDueAtUtc = utc.Add(TimeSpan.FromDays(newInterval));
        var updated = state.WithUpdatedSchedule(
            normalizedKind,
            newInterval,
            newMultiplier,
            newReps,
            newLapses,
            utc,
            nextDueAtUtc,
            outcome,
            questionIdOverride: questionId.Trim(),
            refKey: refKey,
            componentId: componentId,
            topicTitle: topicTitle,
            leechThreshold: leechThreshold,
            subject: subject,
            topic: topic);

        var log = new ReviewLogEntry(
            updated.WorkspaceId,
            updated.QuestionId,
            updated.QuestionKind,
            outcome,
            utc,
            prevInterval,
            newInterval,
            prevMultiplier,
            newMultiplier,
            Math.Max(0, timeSpentMs),
            string.IsNullOrWhiteSpace(sourceSessionWorkspaceId) ? null : sourceSessionWorkspaceId.Trim(),
            updated.RefKey,
            normalizedMode,
            selectedDistractors is { Count: > 0 } ? selectedDistractors : null,
            missedSubItems is { Count: > 0 } ? missedSubItems : null);

        return new ReviewScheduleResult(updated, log);
    }

    private static double ClampMultiplier(double value) =>
        Math.Round(Math.Clamp(value, ReviewCardState.MinMultiplier, ReviewCardState.MaxMultiplier), 4, MidpointRounding.AwayFromZero);

    private static double ClampInterval(double value) =>
        Math.Round(Math.Clamp(value, LapseIntervalDays, MaxIntervalDays), 4, MidpointRounding.AwayFromZero);
}
