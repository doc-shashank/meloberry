namespace Meloberry.Domain.Analytics.SpacedRepetition;

public interface IReviewScheduler
{
    ReviewScheduleResult Schedule(
        ReviewCardState? currentState,
        string workspaceId,
        string questionId,
        string questionKind,
        ReviewOutcome outcome,
        DateTimeOffset reviewedAtUtc,
        long timeSpentMs = 0,
        string? sourceSessionWorkspaceId = null);
}
