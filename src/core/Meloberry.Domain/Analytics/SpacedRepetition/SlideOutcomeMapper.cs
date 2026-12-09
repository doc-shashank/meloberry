namespace Meloberry.Domain.Analytics.SpacedRepetition;

public static class SlideOutcomeMapper
{
    private static readonly HashSet<string> GradedQuestionKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        "mcq",
        "fill-blank",
        "assertion-reason",
        "spot-error",
        "diff",
        "mechanism",
        "relabel",
        "case",
        "classify",
        "match",
        "numeric"
    };

    public static bool IsQuestionKind(string? kind)
    {
        if (string.IsNullOrWhiteSpace(kind)) return false;
        var trimmed = kind.Trim();
        return string.Equals(trimmed, "flashcard", StringComparison.OrdinalIgnoreCase) ||
               GradedQuestionKinds.Contains(trimmed);
    }

    public static string NormalizeQuestionKind(string kind) =>
        (kind ?? string.Empty).Trim().ToLowerInvariant();

    public static (string WorkspaceId, string QuestionId) ResolveCardTarget(
        string reportWorkspaceId,
        SlideAnalysisEntry slide)
    {
        ArgumentNullException.ThrowIfNull(slide);
        if (!string.IsNullOrWhiteSpace(slide.SourceWorkspaceId) &&
            !string.IsNullOrWhiteSpace(slide.SourceQuestionId))
        {
            return (slide.SourceWorkspaceId.Trim(), slide.SourceQuestionId.Trim());
        }

        return ((reportWorkspaceId ?? string.Empty).Trim(), (slide.Id ?? string.Empty).Trim());
    }

    public static ReviewOutcome? MapOutcome(SlideAnalysisEntry slide)
    {
        ArgumentNullException.ThrowIfNull(slide);
        if (!IsQuestionKind(slide.Kind))
            return null;

        var kind = NormalizeQuestionKind(slide.Kind);
        if (kind == "flashcard")
            return MapFlashcardOutcome(slide);

        return MapGradedQuestionOutcome(slide, kind);
    }

    private static ReviewOutcome? MapFlashcardOutcome(SlideAnalysisEntry slide)
    {
        var rating = slide.FlashcardRating?.Trim();
        if (string.IsNullOrWhiteSpace(rating))
            return null;

        if (string.Equals(rating, "needsReview", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(rating, "again", StringComparison.OrdinalIgnoreCase))
        {
            return ReviewOutcome.Again;
        }

        if (string.Equals(rating, "hard", StringComparison.OrdinalIgnoreCase))
            return ReviewOutcome.Hard;

        if (string.Equals(rating, "easy", StringComparison.OrdinalIgnoreCase))
            return ReviewOutcome.Easy;

        if (string.Equals(rating, "known", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(rating, "good", StringComparison.OrdinalIgnoreCase))
        {
            int flips = slide.FlipCount ?? 0;
            if (flips <= 1 && slide.TimeSpentMs is > 0 and <= 12_000)
                return ReviewOutcome.Easy;
            if (flips >= 3 || slide.TimeSpentMs >= 45_000)
                return ReviewOutcome.Hard;
            return ReviewOutcome.Good;
        }

        return null;
    }

    private static ReviewOutcome? MapGradedQuestionOutcome(SlideAnalysisEntry slide, string kind)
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
            bool isComposite = kind is "case" or "relabel" or "diff" or "mechanism";
            long easyCeilingMs = isComposite ? 35_000 : 15_000;
            long hardFloorMs = isComposite ? 180_000 : 90_000;

            if (slide.TimeSpentMs is > 0 && slide.TimeSpentMs <= easyCeilingMs)
                return ReviewOutcome.Easy;
            if (slide.TimeSpentMs >= hardFloorMs)
                return ReviewOutcome.Hard;
            return ReviewOutcome.Good;
        }

        if (attempts >= 3)
            return ReviewOutcome.Again;

        return ReviewOutcome.Hard;
    }
}
