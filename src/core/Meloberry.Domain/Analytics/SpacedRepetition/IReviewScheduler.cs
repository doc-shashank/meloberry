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
        string? sourceSessionWorkspaceId = null,
        string? refKey = null,
        string? componentId = null,
        string? topicTitle = null,
        string sessionMode = SessionModes.Standard,
        IReadOnlyList<string>? selectedDistractors = null,
        IReadOnlyList<SubItemResult>? missedSubItems = null,
        int leechThreshold = ReviewCardState.DefaultLeechThreshold,
        string? subject = null,
        string? topic = null);
}
