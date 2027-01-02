using System.Globalization;
using System.Text;
using Meloberry.Domain.Analytics.SpacedRepetition;
using Meloberry.Domain.Kernel;

namespace Meloberry.Domain.Analytics;

public static class SessionModes
{
    public const string Standard = "standard";
    public const string Review = "review";
    public const string Cram = "cram";

    public static string Normalize(string? mode)
    {
        if (string.IsNullOrWhiteSpace(mode))
            return Standard;

        return mode.Trim().ToLowerInvariant() switch
        {
            Review => Review,
            Cram => Cram,
            _ => Standard
        };
    }

    public static bool IsValid(string? mode) =>
        string.IsNullOrWhiteSpace(mode) ||
        mode.Trim().ToLowerInvariant() is Standard or Review or Cram;
}

public sealed record FlashcardRatingCounts(
    int Again,
    int Hard,
    int Good,
    int Easy);

public sealed record SessionAnalysisSummary(
    int TotalSlides,
    int GradedTotal,
    int GradedCorrectFirstTry,
    int GradedCorrectFinal,
    double GradedAccuracyPercent,
    int FlashcardTotal,
    FlashcardRatingCounts FlashcardRatings,
    int ArticleSlidesViewed);

public sealed record SubItemResult(
    string SubItemId,
    string? Label,
    bool Passed,
    string? SelectedValue = null);

public sealed record ResponseAttachmentDto(
    string AttachmentId,
    string MimeType,
    string Sha256,
    int? WidthPx = null,
    int? HeightPx = null,
    string? DataUri = null,
    string? RelativePath = null);

public sealed record SlideAnalysisEntry(
    int SlideIndex,
    string Id,
    string Kind,
    long ActiveTimeSpentMs,
    int VisitedCount,
    int? CheckAttempts = null,
    IReadOnlyList<int>? SelectedOptionIndices = null,
    IReadOnlyList<int>? CorrectOptionIndices = null,
    bool? FirstTryCorrect = null,
    bool? IsCorrect = null,
    int? FlipCount = null,
    string? FlashcardRating = null,
    string? RefKey = null,
    string? ComponentId = null,
    string? TopicTitle = null,
    long IdlePausedMs = 0,
    IReadOnlyList<SubItemResult>? SubItemResults = null,
    IReadOnlyList<string>? SelectedDistractors = null,
    string? SourceWorkspaceId = null,
    string? SourceQuestionId = null,
    string? SourceRefKey = null,
    string? UserResponse = null,
    bool? ModelAnswerRevealed = null,
    int? RevealCount = null,
    string? RatingSource = null,
    IReadOnlyList<ResponseAttachmentDto>? UserResponseAttachments = null);

public sealed record SessionAnalysisReport(
    string SchemaVersion,
    string WorkspaceId,
    string Title,
    string StartedAtUtc,
    string CompletedAtUtc,
    long TotalDurationMs,
    SessionAnalysisSummary Summary,
    IReadOnlyList<SlideAnalysisEntry> Slides,
    IReadOnlyList<string> WeakItemIds,
    long IdlePausedMs = 0,
    string SessionMode = SessionModes.Standard,
    string? SourceOrigin = null,
    string? Subject = null,
    string? Topic = null)
{
    public const string CurrentSchemaVersion = "1.0";

    public IReadOnlyList<string> ComputeCanonicalWeakItemIds(IQuestionKindCatalog questionKindCatalog)
    {
        ArgumentNullException.ThrowIfNull(questionKindCatalog);
        if (Slides is not { Count: > 0 })
            return [];

        var weak = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var slide in Slides)
        {
            if (slide is null || string.IsNullOrWhiteSpace(slide.Id))
                continue;

            if (SlideOutcomeMapper.IsWeakSlide(slide, questionKindCatalog) && seen.Add(slide.Id))
                weak.Add(slide.Id);
        }

        return weak;
    }

    public string ToMarkdownReport(IQuestionKindCatalog questionKindCatalog)
    {
        ArgumentNullException.ThrowIfNull(questionKindCatalog);
        var normalizedMode = SessionModes.Normalize(SessionMode);
        var ratings = Summary.FlashcardRatings ?? new FlashcardRatingCounts(0, 0, 0, 0);
        var weakIds = WeakItemIds is { Count: > 0 } ? WeakItemIds : ComputeCanonicalWeakItemIds(questionKindCatalog);

        var sb = new StringBuilder();
        sb.AppendLine($"# Meloberry Session Analysis — {WorkspaceId}\n")
          .AppendLine($"- **Title:** {Title}")
          .AppendLine($"- **Mode:** {normalizedMode}")
          .AppendLine($"- **Started (UTC):** {StartedAtUtc}")
          .AppendLine($"- **Completed (UTC):** {CompletedAtUtc}")
          .AppendLine($"- **Active Duration:** {(TotalDurationMs / 1000.0).ToString("F1", CultureInfo.InvariantCulture)}s" +
                      (IdlePausedMs > 0 ? $" (idle paused: {(IdlePausedMs / 1000.0).ToString("F1", CultureInfo.InvariantCulture)}s)" : string.Empty));
        if (!string.IsNullOrWhiteSpace(SourceOrigin))
            sb.AppendLine($"- **Origin:** {SourceOrigin}");
        sb.AppendLine()
          .AppendLine("## Summary\n")
          .AppendLine($"- **Total Content Slides:** {Summary.TotalSlides}")
          .AppendLine($"- **Graded Questions:** {Summary.GradedCorrectFinal} / {Summary.GradedTotal} correct ({Summary.GradedAccuracyPercent.ToString("F1", CultureInfo.InvariantCulture)}% | First-try: {Summary.GradedCorrectFirstTry})")
          .AppendLine($"- **Flashcards:** {ratings.Again} again, {ratings.Hard} hard, {ratings.Good} good, {ratings.Easy} easy (of {Summary.FlashcardTotal})")
          .AppendLine($"- **Articles Viewed:** {Summary.ArticleSlidesViewed}\n");

        if (weakIds.Count > 0)
        {
            sb.AppendLine("## Weak / Review Items\n");
            foreach (var id in weakIds) sb.AppendLine($"- `{id}`");
            sb.AppendLine();
        }

        sb.AppendLine("## Per-Slide Breakdown\n")
          .AppendLine("| # | ID | RefKey | Kind | Active (s) | Visits | Result / Details |")
          .AppendLine("| :---: | :--- | :--- | :--- | ---: | ---: | :--- |");
        foreach (var s in Slides)
        {
            var seconds = (s.ActiveTimeSpentMs / 1000.0).ToString("F1", CultureInfo.InvariantCulture);
            var refKeyCell = string.IsNullOrWhiteSpace(s.RefKey) ? "—" : $"`{s.RefKey}`";
            string details;
            if (questionKindCatalog.IsFlashcardKind(s.Kind))
            {
                details = $"Flips: {s.FlipCount ?? 0}, Rating: {s.FlashcardRating ?? "unrated"}";
            }
            else if (questionKindCatalog.IsFreeRecallKind(s.Kind))
            {
                int chars = string.IsNullOrWhiteSpace(s.UserResponse) ? 0 : s.UserResponse.Trim().Length;
                details = $"Rating: {s.FlashcardRating ?? "unrated"}, Reveals: {s.RevealCount ?? 0}, Response: {chars} chars";
            }
            else if (questionKindCatalog.IsGradedKind(s.Kind))
            {
                var parts = new List<string>
                {
                    $"Correct: {(s.IsCorrect == true ? "Yes" : "No")}",
                    $"Checks: {s.CheckAttempts ?? 0}"
                };
                if (s.SelectedOptionIndices is { Count: > 0 })
                    parts.Add($"Selected: [{string.Join(",", s.SelectedOptionIndices)}]");
                if (s.SelectedDistractors is { Count: > 0 })
                    parts.Add($"Distractors: {string.Join("; ", s.SelectedDistractors)}");
                if (s.SubItemResults is { Count: > 0 })
                {
                    int passed = s.SubItemResults.Count(sub => sub.Passed);
                    parts.Add($"Sub-items: {passed}/{s.SubItemResults.Count}");
                }
                details = string.Join(", ", parts);
            }
            else
            {
                details = s.VisitedCount > 0 ? "Viewed" : "Skipped";
            }

            sb.AppendLine($"| {s.SlideIndex} | `{s.Id}` | {refKeyCell} | {s.Kind} | {seconds} | {s.VisitedCount} | {details} |");
        }

        return sb.ToString().TrimEnd();
    }
}
