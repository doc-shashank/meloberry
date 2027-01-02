using Meloberry.Domain.Kernel;

namespace Meloberry.Domain.Analytics.SpacedRepetition;

public sealed record MappedSlideOutcome(
    ReviewOutcome Outcome,
    string RatingSource);

public static class SlideOutcomeMapper
{
    public static bool IsQuestionKind(string? kind, IQuestionKindCatalog questionKindCatalog)
    {
        ArgumentNullException.ThrowIfNull(questionKindCatalog);
        return questionKindCatalog.IsQuestionKind(kind);
    }

    public static bool IsGradedKind(string? kind, IQuestionKindCatalog questionKindCatalog)
    {
        ArgumentNullException.ThrowIfNull(questionKindCatalog);
        return questionKindCatalog.IsGradedKind(kind);
    }

    public static bool IsFlashcardKind(string? kind, IQuestionKindCatalog questionKindCatalog)
    {
        ArgumentNullException.ThrowIfNull(questionKindCatalog);
        return questionKindCatalog.IsFlashcardKind(kind);
    }

    public static bool IsFreeRecallKind(string? kind, IQuestionKindCatalog questionKindCatalog)
    {
        ArgumentNullException.ThrowIfNull(questionKindCatalog);
        return questionKindCatalog.IsFreeRecallKind(kind);
    }

    public static string NormalizeQuestionKind(string kind) =>
        (kind ?? string.Empty).Trim().ToLowerInvariant();

    public static (string WorkspaceId, string QuestionId, string? RefKey) ResolveCardTarget(
        string reportWorkspaceId,
        SlideAnalysisEntry slide)
    {
        ArgumentNullException.ThrowIfNull(slide);
        var resolvedRefKey = !string.IsNullOrWhiteSpace(slide.SourceRefKey)
            ? slide.SourceRefKey.Trim().ToLowerInvariant()
            : (!string.IsNullOrWhiteSpace(slide.RefKey) ? slide.RefKey.Trim().ToLowerInvariant() : null);

        if (!string.IsNullOrWhiteSpace(slide.SourceWorkspaceId) &&
            !string.IsNullOrWhiteSpace(slide.SourceQuestionId))
        {
            return (slide.SourceWorkspaceId.Trim(), slide.SourceQuestionId.Trim(), resolvedRefKey);
        }

        return ((reportWorkspaceId ?? string.Empty).Trim(), (slide.Id ?? string.Empty).Trim(), resolvedRefKey);
    }

    public static bool IsWeakSlide(SlideAnalysisEntry slide, IQuestionKindCatalog questionKindCatalog)
    {
        ArgumentNullException.ThrowIfNull(slide);
        ArgumentNullException.ThrowIfNull(questionKindCatalog);
        var outcome = MapOutcome(slide, questionKindCatalog);
        if (outcome == ReviewOutcome.Again)
            return true;

        if (slide.SubItemResults is { Count: > 0 } subs && subs.Any(r => r is not null && !r.Passed))
            return true;

        return false;
    }

    public static ReviewOutcome? MapOutcome(SlideAnalysisEntry slide, IQuestionKindCatalog questionKindCatalog) =>
        MapOutcomeWithSource(slide, questionKindCatalog)?.Outcome;

    public static MappedSlideOutcome? MapOutcomeWithSource(SlideAnalysisEntry slide, IQuestionKindCatalog questionKindCatalog)
    {
        ArgumentNullException.ThrowIfNull(slide);
        ArgumentNullException.ThrowIfNull(questionKindCatalog);
        if (!questionKindCatalog.TryGet(slide.Kind, out var descriptor))
            return null;

        return descriptor.GradingKind switch
        {
            QuestionGradingKind.Flashcard => MapFlashcardOutcome(slide, descriptor) is { } fc
                ? new MappedSlideOutcome(fc, ReviewRatingSource.Normalize(slide.RatingSource, ReviewRatingSource.Self))
                : null,
            QuestionGradingKind.FreeRecall => MapFreeRecallOutcome(slide) is { } fr
                ? new MappedSlideOutcome(fr, ReviewRatingSource.Normalize(slide.RatingSource, ReviewRatingSource.Self))
                : null,
            QuestionGradingKind.Graded => MapGradedQuestionOutcome(slide, descriptor) is { } gr
                ? new MappedSlideOutcome(gr, ReviewRatingSource.Normalize(slide.RatingSource, ReviewRatingSource.Auto))
                : null,
            _ => null
        };
    }

    private static ReviewOutcome? MapFreeRecallOutcome(SlideAnalysisEntry slide)
    {
        var rating = slide.FlashcardRating?.Trim();
        if (string.IsNullOrWhiteSpace(rating))
            return null;

        return rating.ToLowerInvariant() switch
        {
            "again" => ReviewOutcome.Again,
            "hard" => ReviewOutcome.Hard,
            "good" => ReviewOutcome.Good,
            "easy" => ReviewOutcome.Easy,
            _ => null
        };
    }

    private static ReviewOutcome? MapFlashcardOutcome(SlideAnalysisEntry slide, QuestionKindDescriptor descriptor)
    {
        var rating = slide.FlashcardRating?.Trim();
        if (string.IsNullOrWhiteSpace(rating))
            return null;

        if (string.Equals(rating, "again", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(rating, "needsReview", StringComparison.OrdinalIgnoreCase))
            return ReviewOutcome.Again;

        if (string.Equals(rating, "hard", StringComparison.OrdinalIgnoreCase))
            return ReviewOutcome.Hard;

        if (string.Equals(rating, "good", StringComparison.OrdinalIgnoreCase))
            return ReviewOutcome.Good;

        if (string.Equals(rating, "easy", StringComparison.OrdinalIgnoreCase))
            return ReviewOutcome.Easy;

        if (string.Equals(rating, "known", StringComparison.OrdinalIgnoreCase))
        {
            int flips = slide.FlipCount ?? 0;
            if (flips <= 1 && slide.ActiveTimeSpentMs is > 0 && slide.ActiveTimeSpentMs <= descriptor.EasyCeilingMs)
                return ReviewOutcome.Easy;
            if (flips >= 3 || slide.ActiveTimeSpentMs >= descriptor.HardFloorMs)
                return ReviewOutcome.Hard;
            return ReviewOutcome.Good;
        }

        return null;
    }

    private static ReviewOutcome? MapGradedQuestionOutcome(SlideAnalysisEntry slide, QuestionKindDescriptor descriptor)
    {
        int attempts = slide.CheckAttempts ?? 0;
        if (slide.VisitedCount <= 0 && attempts <= 0 && slide.IsCorrect is null)
            return null;

        if (attempts <= 0 && slide.IsCorrect is null)
            return null;

        if (slide.IsCorrect != true)
            return ReviewOutcome.Again;

        if (slide.FirstTryCorrect == true && attempts <= 1)
        {
            if (slide.ActiveTimeSpentMs is > 0 && slide.ActiveTimeSpentMs <= descriptor.EasyCeilingMs)
                return ReviewOutcome.Easy;
            if (slide.ActiveTimeSpentMs >= descriptor.HardFloorMs)
                return ReviewOutcome.Hard;
            return ReviewOutcome.Good;
        }

        if (attempts >= 3)
            return ReviewOutcome.Again;

        return ReviewOutcome.Hard;
    }
}
