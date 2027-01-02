namespace Meloberry.Domain.Analytics.SpacedRepetition;

public sealed class DynamicMultiplierReviewScheduler : IReviewScheduler
{
    public const double LapseIntervalDays = 0.25;
    public const double FirstHardIntervalDays = 0.5;
    public const double FirstGoodIntervalDays = 1.0;
    public const double FirstEasyIntervalDays = 3.0;
    public const double MaxIntervalDays = 365.0;

    public string SchedulerId => ReviewCardState.DefaultSchedulerId;

    public ReviewScheduleResult Schedule(ReviewScheduleRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.WorkspaceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.QuestionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.QuestionKind);

        var normalizedKind = SlideOutcomeMapper.NormalizeQuestionKind(request.QuestionKind);
        var normalizedMode = SessionModes.Normalize(request.SessionMode);
        var normalizedRatingSource = ReviewRatingSource.Normalize(request.RatingSource);
        var utc = request.ReviewedAtUtc.ToUniversalTime();
        var state = request.CurrentState ?? ReviewCardState.CreateNew(
            request.WorkspaceId,
            request.QuestionId,
            normalizedKind,
            utc,
            request.RefKey,
            request.ComponentId,
            request.TopicTitle,
            request.Subject,
            request.Topic,
            SchedulerId).Value;

        var stateBefore = state.Phase;
        double elapsedDays = state.LastReviewedAtUtc.HasValue
            ? Math.Max(0.0, Math.Round((utc - state.LastReviewedAtUtc.Value).TotalDays, 4, MidpointRounding.AwayFromZero))
            : 0.0;
        bool isSameDayReview = state.LastReviewedAtUtc.HasValue &&
            elapsedDays < 1.0 &&
            state.LastReviewedAtUtc.Value.UtcDateTime.Date == utc.UtcDateTime.Date;

        double prevInterval = state.IntervalDays;
        double prevMultiplier = state.Multiplier;
        int prevReps = state.Reps;
        int prevLapses = state.Lapses;

        double newMultiplier;
        double newInterval;
        int newReps;
        int newLapses;
        ReviewCardPhase stateAfter;

        if (request.Outcome == ReviewOutcome.Again)
        {
            newMultiplier = ClampMultiplier(prevMultiplier * 0.80);
            newInterval = LapseIntervalDays;
            newReps = 0;
            newLapses = prevLapses + 1;
            stateAfter = stateBefore == ReviewCardPhase.New
                ? ReviewCardPhase.Learning
                : ReviewCardPhase.Relearning;
        }
        else if (prevReps == 0)
        {
            newReps = 1;
            newLapses = prevLapses;
            switch (request.Outcome)
            {
                case ReviewOutcome.Hard:
                    newMultiplier = ClampMultiplier(prevMultiplier * 0.92);
                    newInterval = FirstHardIntervalDays;
                    stateAfter = ReviewCardPhase.Learning;
                    break;
                case ReviewOutcome.Easy:
                    newMultiplier = ClampMultiplier(prevMultiplier * 1.12);
                    newInterval = FirstEasyIntervalDays;
                    stateAfter = ReviewCardPhase.Review;
                    break;
                default: // Good
                    newMultiplier = ClampMultiplier(prevMultiplier);
                    newInterval = FirstGoodIntervalDays;
                    stateAfter = ReviewCardPhase.Review;
                    break;
            }
        }
        else
        {
            double baseInterval = Math.Max(FirstHardIntervalDays, prevInterval);
            newReps = prevReps + 1;
            newLapses = prevLapses;
            stateAfter = ReviewCardPhase.Review;

            switch (request.Outcome)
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
            request.Outcome,
            questionIdOverride: request.QuestionId.Trim(),
            refKey: request.RefKey,
            componentId: request.ComponentId,
            topicTitle: request.TopicTitle,
            leechThreshold: request.LeechThreshold,
            subject: request.Subject,
            topic: request.Topic,
            phase: stateAfter,
            elapsedDays: elapsedDays,
            scheduledDays: newInterval,
            schedulerId: SchedulerId);

        var trimmedResponse = string.IsNullOrWhiteSpace(request.UserResponse) ? null : request.UserResponse.Trim();

        var log = new ReviewLogEntry(
            updated.WorkspaceId,
            updated.QuestionId,
            updated.QuestionKind,
            request.Outcome,
            utc,
            prevInterval,
            newInterval,
            prevMultiplier,
            newMultiplier,
            Math.Max(0, request.TimeSpentMs),
            string.IsNullOrWhiteSpace(request.SourceSessionWorkspaceId) ? null : request.SourceSessionWorkspaceId.Trim(),
            updated.RefKey,
            normalizedMode,
            request.SelectedDistractors is { Count: > 0 } ? request.SelectedDistractors : null,
            request.MissedSubItems is { Count: > 0 } ? request.MissedSubItems : null,
            StateBefore: stateBefore,
            StateAfter: stateAfter,
            ElapsedDays: elapsedDays,
            ScheduledDays: newInterval,
            IsSameDayReview: isSameDayReview,
            RatingSource: normalizedRatingSource,
            UserResponse: trimmedResponse,
            ModelAnswerRevealed: request.ModelAnswerRevealed,
            RevealCount: request.RevealCount,
            UserResponseAttachments: request.UserResponseAttachments is { Count: > 0 } ? request.UserResponseAttachments : null);

        return new ReviewScheduleResult(updated, log);
    }

    private static double ClampMultiplier(double value) =>
        Math.Round(Math.Clamp(value, ReviewCardState.MinMultiplier, ReviewCardState.MaxMultiplier), 4, MidpointRounding.AwayFromZero);

    private static double ClampInterval(double value) =>
        Math.Round(Math.Clamp(value, LapseIntervalDays, MaxIntervalDays), 4, MidpointRounding.AwayFromZero);
}
