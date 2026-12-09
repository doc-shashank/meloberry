using Meloberry.Domain.Analytics;
using Meloberry.Domain.Analytics.SpacedRepetition;

namespace Meloberry.Application.Analytics;

public sealed record RecordAnalysisToScheduleCommand(
    SessionAnalysisReport Report,
    DateTimeOffset? ReviewedAtUtcOverride = null);

public sealed record RecordAnalysisToScheduleResponse(
    string ReportWorkspaceId,
    string CompletedAtUtc,
    bool AlreadyIngested,
    int CardsUpdated,
    int SlidesSkipped);

public sealed record GetDueReviewQueueQuery(
    int Limit = 30,
    string? WorkspaceId = null,
    string? QuestionKind = null,
    DateTimeOffset? AsOfUtc = null);

public sealed record DueReviewCardDto(
    string WorkspaceId,
    string QuestionId,
    string QuestionKind,
    double IntervalDays,
    double Multiplier,
    int Reps,
    int Lapses,
    DateTimeOffset? LastReviewedAtUtc,
    DateTimeOffset NextDueAtUtc,
    string? LastOutcome,
    bool IsDue);

public sealed record ReviewQueueStatusResponse(
    int TotalTrackedCards,
    int DueCount,
    DateTimeOffset? NextDueAtUtc,
    IReadOnlyList<DueReviewCardDto> DueCards);

public interface IReviewScheduleStore
{
    Task<bool> HasIngestedReportAsync(
        string reportWorkspaceId,
        string completedAtUtc,
        CancellationToken cancellationToken = default);

    Task<ReviewCardState?> GetCardAsync(
        string workspaceId,
        string questionId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ReviewCardState>> GetAllCardsAsync(
        string? workspaceIdFilter = null,
        string? questionKindFilter = null,
        CancellationToken cancellationToken = default);

    Task<bool> RecordReportIngestionAtomicAsync(
        string reportWorkspaceId,
        string completedAtUtc,
        DateTimeOffset ingestedAtUtc,
        IReadOnlyList<ReviewScheduleResult> updates,
        CancellationToken cancellationToken = default);

    Task<int> PruneCardsAsync(
        IReadOnlyCollection<(string WorkspaceId, string QuestionId)> cardsToRemove,
        CancellationToken cancellationToken = default);
}
