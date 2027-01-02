using Meloberry.Domain.Analytics;
using Meloberry.Domain.Analytics.SpacedRepetition;

namespace Meloberry.Application.Analytics;

public sealed record RecordAnalysisToScheduleCommand(
    SessionAnalysisReport Report,
    DateTimeOffset? ReviewedAtUtcOverride = null,
    bool UpdateScheduleOnCram = false,
    int LeechThreshold = ReviewCardState.DefaultLeechThreshold);

public sealed record RecordAnalysisToScheduleResponse(
    string ReportWorkspaceId,
    string CompletedAtUtc,
    bool AlreadyIngested,
    int CardsUpdated,
    int SlidesSkipped,
    int ReconciledRefKeys = 0,
    bool ScheduleModified = true);

public sealed record GetDueReviewQueueQuery(
    int Limit = 30,
    string? WorkspaceId = null,
    string? QuestionKind = null,
    DateTimeOffset? AsOfUtc = null,
    bool LeechesOnly = false,
    IReadOnlyList<string>? WorkspaceIdsFilter = null);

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
    bool IsDue,
    string? RefKey = null,
    string? ComponentId = null,
    string? TopicTitle = null,
    bool IsLeech = false,
    string? Subject = null,
    string? Topic = null);

public sealed record ReviewQueueStatusResponse(
    int TotalTrackedCards,
    int DueCount,
    DateTimeOffset? NextDueAtUtc,
    IReadOnlyList<DueReviewCardDto> DueCards,
    int LeechCount = 0);

public sealed record DueCardsPageResult(
    int TotalTrackedCards,
    int DueCount,
    int LeechCount,
    DateTimeOffset? NextDueAtUtc,
    IReadOnlyList<ReviewCardState> DueCards);

public sealed record IngestedReportRecord(
    string WorkspaceId,
    string CompletedAtUtc,
    string SessionMode,
    DateTimeOffset IngestedAtUtc,
    double GradedAccuracyPercent,
    long TotalDurationMs,
    string? Title = null,
    int GradedTotal = 0,
    int GradedCorrectFirstTry = 0,
    int GradedCorrectFinal = 0,
    int FlashcardTotal = 0,
    int WeakItemCount = 0,
    string? Subject = null,
    string? Topic = null);

public sealed record RefKeyIdentityMapping(
    string QuestionId,
    string? RefKey,
    string? ComponentId,
    string? TopicTitle,
    string QuestionKind);

public sealed record RekeyedCardReference(
    string WorkspaceId,
    string OldQuestionId,
    string NewQuestionId);

public sealed record ExamTargetDto(
    string WorkspaceId,
    string ExamName,
    DateTimeOffset TargetDateUtc,
    int DailyCap,
    DateTimeOffset UpdatedAtUtc);

public sealed record AnalyticsKpiSummaryDto(
    int TotalTrackedCards,
    int DueTodayCount,
    int OverdueCount,
    int CurrentStreakDays,
    int BestStreakDays,
    double RecentFirstTryAccuracyPercent,
    double RecentFinalAccuracyPercent,
    int ActiveLeechCount,
    int TotalReviewsInWindow,
    int SessionsInWindow);

public sealed record ForecastDayPointDto(
    string DateIso,
    int DueCount);

public sealed record AccuracyTrendPointDto(
    string DateIso,
    int ReviewCount,
    int PassedCount,
    double AccuracyPercent);

public sealed record TopicMasteryDto(
    string WorkspaceId,
    string? ComponentId,
    string TopicTitle,
    int CardCount,
    int MasteredCount,
    int DueCount,
    int LeechCount,
    double MasteryPercent,
    double AvgMultiplier);

public sealed record WeakCardDiagnosticDto(
    string WorkspaceId,
    string QuestionId,
    string? RefKey,
    string? ComponentId,
    string? TopicTitle,
    string QuestionKind,
    int Lapses,
    int Reps,
    double IntervalDays,
    double Multiplier,
    bool IsLeech,
    DateTimeOffset NextDueAtUtc,
    long AvgTimeSpentMs,
    int ReviewCount,
    IReadOnlyList<string> TopDistractors,
    IReadOnlyList<string> TopMissedSubItems);

public sealed record IngestedSessionSummaryDto(
    string WorkspaceId,
    string? Title,
    string CompletedAtUtc,
    string SessionMode,
    double GradedAccuracyPercent,
    long TotalDurationMs,
    int GradedTotal,
    int GradedCorrectFirstTry,
    int GradedCorrectFinal,
    int FlashcardTotal,
    int WeakItemCount,
    string? Subject = null,
    string? Topic = null);

public sealed record AnalyticsDashboardResponse(
    string? WorkspaceFilter,
    int? WindowDays,
    int LeechThreshold,
    AnalyticsKpiSummaryDto Kpis,
    IReadOnlyList<ForecastDayPointDto> Forecast14Days,
    IReadOnlyList<AccuracyTrendPointDto> AccuracyTrend,
    IReadOnlyList<TopicMasteryDto> TopicMastery,
    IReadOnlyList<WeakCardDiagnosticDto> WeakCards,
    IReadOnlyList<ExamTargetDto> ExamTargets,
    IReadOnlyList<IngestedSessionSummaryDto> RecentSessions,
    IReadOnlyList<string> TrackedWorkspaceIds);

public sealed record LatestResponseSnapshotDto(
    string WorkspaceId,
    string QuestionId,
    string? UserResponse,
    bool? ModelAnswerRevealed,
    int? RevealCount,
    DateTimeOffset ReviewedAtUtc,
    IReadOnlyList<ResponseAttachmentDto>? Attachments = null);

public sealed record RecordReviewFeedbackCommand(
    string WorkspaceId,
    string QuestionId,
    string CritiqueMarkdown,
    string? RefKey = null,
    long? ReviewLogId = null,
    string Source = "ai-agent",
    ReviewOutcome? SuggestedOutcome = null,
    double? ScorePercent = null,
    IReadOnlyList<string>? MatchedKeyPoints = null,
    IReadOnlyList<string>? MissedKeyPoints = null,
    string? RecommendedAction = null);

public sealed record ListReviewFeedbackQuery(
    string? WorkspaceId = null,
    string? QuestionId = null,
    int Limit = 25);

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

    Task<ReviewCardState?> GetCardByRefKeyAsync(
        string workspaceId,
        string refKey,
        CancellationToken cancellationToken = default);

    Task<DueCardsPageResult> QueryDueCardsAsync(
        DateTimeOffset asOfUtc,
        int limit,
        string? workspaceIdFilter = null,
        string? questionKindFilter = null,
        bool leechesOnly = false,
        IReadOnlyList<string>? workspaceIdsFilter = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ReviewCardState>> GetAllCardsAsync(
        string? workspaceIdFilter = null,
        string? questionKindFilter = null,
        bool leechesOnly = false,
        CancellationToken cancellationToken = default);

    Task<bool> RecordReportIngestionAtomicAsync(
        IngestedReportRecord reportRecord,
        IReadOnlyList<ReviewCardState> cardUpserts,
        IReadOnlyList<ReviewLogEntry> logEntries,
        IReadOnlyList<RekeyedCardReference>? rekeyedCards = null,
        CancellationToken cancellationToken = default);

    Task<int> PruneCardsAsync(
        IReadOnlyCollection<(string WorkspaceId, string QuestionId)> cardsToRemove,
        CancellationToken cancellationToken = default);

    Task<int> ReconcileWorkspaceRefKeysAsync(
        string workspaceId,
        IReadOnlyList<RefKeyIdentityMapping> currentQuestions,
        CancellationToken cancellationToken = default);

    Task UpsertExamTargetAsync(
        ExamTargetDto target,
        CancellationToken cancellationToken = default);

    Task<bool> DeleteExamTargetAsync(
        string workspaceId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ExamTargetDto>> GetExamTargetsAsync(
        string? workspaceIdFilter = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<WeakCardDiagnosticDto>> GetWeakCardDiagnosticsAsync(
        string? workspaceIdFilter = null,
        int limit = 25,
        bool leechesOnly = false,
        IReadOnlyList<string>? workspaceIdsFilter = null,
        string? questionKindFilter = null,
        CancellationToken cancellationToken = default);

    Task AddFeedbackAsync(
        ReviewFeedbackRecord feedback,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ReviewFeedbackRecord>> GetFeedbackAsync(
        string? workspaceIdFilter = null,
        string? questionIdFilter = null,
        int limit = 25,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyDictionary<(string WorkspaceId, string QuestionId), LatestResponseSnapshotDto>> GetLatestResponsesByCardAsync(
        IReadOnlyCollection<(string WorkspaceId, string QuestionId)> cardKeys,
        CancellationToken cancellationToken = default);

    Task<AnalyticsDashboardResponse> GetDashboardSnapshotAsync(
        string? workspaceIdFilter = null,
        int? windowDays = 30,
        DateTimeOffset? asOfUtc = null,
        int leechThreshold = ReviewCardState.DefaultLeechThreshold,
        IReadOnlyList<string>? workspaceIdsFilter = null,
        CancellationToken cancellationToken = default);

    Task<int> RecalculateLeechesAsync(
        int leechThreshold,
        CancellationToken cancellationToken = default);

    Task DeleteWorkspaceDataAsync(
        string workspaceId,
        CancellationToken cancellationToken = default);
}

public interface IStudySidecarObserver
{
    Task OnAnalysisRecordedAsync(
        SessionAnalysisReport report,
        IReadOnlyCollection<string> affectedWorkspaceIds,
        CancellationToken cancellationToken = default);
}
