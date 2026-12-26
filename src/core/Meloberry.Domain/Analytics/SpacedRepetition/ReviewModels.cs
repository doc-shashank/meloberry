using Meloberry.Domain.Kernel;

namespace Meloberry.Domain.Analytics.SpacedRepetition;

public enum ReviewOutcome
{
    Again = 0,
    Hard = 1,
    Good = 2,
    Easy = 3
}

public sealed class ReviewCardState
{
    public const double DefaultMultiplier = 2.0;
    public const double MinMultiplier = 1.3;
    public const double MaxMultiplier = 3.5;
    public const int DefaultLeechThreshold = 4;

    private ReviewCardState(
        string workspaceId,
        string questionId,
        string questionKind,
        double intervalDays,
        double multiplier,
        int reps,
        int lapses,
        DateTimeOffset? lastReviewedAtUtc,
        DateTimeOffset nextDueAtUtc,
        ReviewOutcome? lastOutcome,
        string? refKey,
        string? componentId,
        string? topicTitle,
        bool isLeech,
        string? subject = null,
        string? topic = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(questionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(questionKind);

        WorkspaceId = workspaceId.Trim();
        QuestionId = questionId.Trim();
        QuestionKind = questionKind.Trim().ToLowerInvariant();
        IntervalDays = Math.Max(0.0, intervalDays);
        Multiplier = Math.Clamp(multiplier, MinMultiplier, MaxMultiplier);
        Reps = Math.Max(0, reps);
        Lapses = Math.Max(0, lapses);
        LastReviewedAtUtc = lastReviewedAtUtc?.ToUniversalTime();
        NextDueAtUtc = nextDueAtUtc.ToUniversalTime();
        LastOutcome = lastOutcome;
        RefKey = NormalizeOptionalKey(refKey);
        ComponentId = NormalizeOptionalText(componentId);
        TopicTitle = NormalizeOptionalText(topicTitle);
        IsLeech = isLeech;
        Subject = NormalizeOptionalText(subject);
        Topic = NormalizeOptionalText(topic);
    }

    public string WorkspaceId { get; private set; }
    public string QuestionId { get; private set; }
    public string QuestionKind { get; private set; }
    public double IntervalDays { get; private set; }
    public double Multiplier { get; private set; }
    public int Reps { get; private set; }
    public int Lapses { get; private set; }
    public DateTimeOffset? LastReviewedAtUtc { get; private set; }
    public DateTimeOffset NextDueAtUtc { get; private set; }
    public ReviewOutcome? LastOutcome { get; private set; }
    public string? RefKey { get; private set; }
    public string? ComponentId { get; private set; }
    public string? TopicTitle { get; private set; }
    public bool IsLeech { get; private set; }
    public string? Subject { get; private set; }
    public string? Topic { get; private set; }

    public bool IsDue(DateTimeOffset asOfUtc) => NextDueAtUtc <= asOfUtc.ToUniversalTime();

    public static Result<ReviewCardState> CreateNew(
        string workspaceId,
        string questionId,
        string questionKind,
        DateTimeOffset initialDueAtUtc,
        string? refKey = null,
        string? componentId = null,
        string? topicTitle = null,
        string? subject = null,
        string? topic = null)
    {
        if (string.IsNullOrWhiteSpace(workspaceId))
            return new Error("Review.InvalidWorkspaceId", "Workspace ID is required for review card state.", ErrorType.Validation);
        if (string.IsNullOrWhiteSpace(questionId))
            return new Error("Review.InvalidQuestionId", "Question ID is required for review card state.", ErrorType.Validation);
        if (string.IsNullOrWhiteSpace(questionKind))
            return new Error("Review.InvalidQuestionKind", "Question kind is required for review card state.", ErrorType.Validation);

        return new ReviewCardState(
            workspaceId,
            questionId,
            questionKind,
            intervalDays: 0.0,
            multiplier: DefaultMultiplier,
            reps: 0,
            lapses: 0,
            lastReviewedAtUtc: null,
            nextDueAtUtc: initialDueAtUtc.ToUniversalTime(),
            lastOutcome: null,
            refKey: refKey,
            componentId: componentId,
            topicTitle: topicTitle,
            isLeech: false,
            subject: subject,
            topic: topic);
    }

    public static ReviewCardState Rehydrate(
        string workspaceId,
        string questionId,
        string questionKind,
        double intervalDays,
        double multiplier,
        int reps,
        int lapses,
        DateTimeOffset? lastReviewedAtUtc,
        DateTimeOffset nextDueAtUtc,
        ReviewOutcome? lastOutcome = null,
        string? refKey = null,
        string? componentId = null,
        string? topicTitle = null,
        bool? isLeech = null,
        string? subject = null,
        string? topic = null) =>
        new(
            workspaceId,
            questionId,
            questionKind,
            intervalDays,
            multiplier,
            reps,
            lapses,
            lastReviewedAtUtc,
            nextDueAtUtc,
            lastOutcome,
            refKey,
            componentId,
            topicTitle,
            isLeech ?? (lapses >= DefaultLeechThreshold),
            subject,
            topic);

    public ReviewCardState WithUpdatedSchedule(
        string questionKind,
        double intervalDays,
        double multiplier,
        int reps,
        int lapses,
        DateTimeOffset reviewedAtUtc,
        DateTimeOffset nextDueAtUtc,
        ReviewOutcome outcome,
        string? questionIdOverride = null,
        string? refKey = null,
        string? componentId = null,
        string? topicTitle = null,
        int leechThreshold = DefaultLeechThreshold,
        string? subject = null,
        string? topic = null)
    {
        int effectiveThreshold = Math.Max(1, leechThreshold);
        return new(
            WorkspaceId,
            string.IsNullOrWhiteSpace(questionIdOverride) ? QuestionId : questionIdOverride,
            string.IsNullOrWhiteSpace(questionKind) ? QuestionKind : questionKind,
            intervalDays,
            multiplier,
            reps,
            lapses,
            reviewedAtUtc,
            nextDueAtUtc,
            outcome,
            NormalizeOptionalKey(refKey) ?? RefKey,
            NormalizeOptionalText(componentId) ?? ComponentId,
            NormalizeOptionalText(topicTitle) ?? TopicTitle,
            lapses >= effectiveThreshold,
            NormalizeOptionalText(subject) ?? Subject,
            NormalizeOptionalText(topic) ?? Topic);
    }

    private static string? NormalizeOptionalKey(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant();

    private static string? NormalizeOptionalText(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

public sealed record ReviewLogEntry(
    string WorkspaceId,
    string QuestionId,
    string QuestionKind,
    ReviewOutcome Outcome,
    DateTimeOffset ReviewedAtUtc,
    double PreviousIntervalDays,
    double NewIntervalDays,
    double PreviousMultiplier,
    double NewMultiplier,
    long TimeSpentMs,
    string? SourceSessionWorkspaceId = null,
    string? RefKey = null,
    string SessionMode = SessionModes.Standard,
    IReadOnlyList<string>? SelectedDistractors = null,
    IReadOnlyList<SubItemResult>? MissedSubItems = null);

public sealed record ReviewScheduleResult(
    ReviewCardState UpdatedState,
    ReviewLogEntry LogEntry);
