using System.Text.Json;
using Meloberry.Application.Analytics;
using Meloberry.Application.Kernel;
using Meloberry.Domain.Analytics;
using Meloberry.Domain.Kernel;

namespace Meloberry.Infrastructure.Analytics;

public sealed class AnalysisReportStore(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IQuestionKindCatalog questionKindCatalog) : IAnalysisReportStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    public Result<SessionAnalysisReport> ParseAndValidateReport(string rawReportJson, string sourceLabel = "analysis.json") =>
        ParseAndValidateReportCore(rawReportJson, sourceLabel, allowEmptySlides: false);

    private Result<SessionAnalysisReport> ParseAndValidateReportCore(
        string rawReportJson,
        string sourceLabel,
        bool allowEmptySlides)
    {
        if (string.IsNullOrWhiteSpace(rawReportJson))
            return AnalysisErrors.InvalidReportFormat(sourceLabel, "Report payload is empty.");

        SessionAnalysisReport? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<SessionAnalysisReport>(rawReportJson.TrimStart('\uFEFF'), JsonOptions);
        }
        catch (JsonException ex)
        {
            return AnalysisErrors.InvalidReportFormat(sourceLabel, ex.Message);
        }

        if (!IsValidReport(parsed, allowEmptySlides, out var invalidReason))
        {
            return AnalysisErrors.InvalidReportFormat(sourceLabel, invalidReason);
        }

        var normalizedMode = SessionModes.Normalize(parsed!.SessionMode);
        var canonicalWeak = parsed.ComputeCanonicalWeakItemIds(questionKindCatalog);
        var mergedWeak = parsed.WeakItemIds is { Count: > 0 }
            ? parsed.WeakItemIds.Concat(canonicalWeak).Distinct(StringComparer.Ordinal).ToList()
            : canonicalWeak;

        return parsed with
        {
            SessionMode = normalizedMode,
            WeakItemIds = mergedWeak
        };
    }

    public async Task<Result<IReadOnlyList<SessionAnalysisReport>>> LoadReportsAsync(string webAppOrReportPath, CancellationToken cancellationToken = default)
    {
        var fullPath = workingDirectoryProvider.NormalizeDirectoryPath(webAppOrReportPath.Trim());
        if (File.Exists(fullPath))
        {
            var single = await DeserializeReportFileAsync(fullPath, cancellationToken);
            return single.IsSuccess ? new List<SessionAnalysisReport> { single.Value } : single.Error!;
        }
        if (!Directory.Exists(fullPath)) return AnalysisErrors.WebAppOrReportNotFound(webAppOrReportPath);

        var reportsDir = Path.Combine(fullPath, "reports");
        var distinctFiles = Directory.Exists(reportsDir)
            ? Directory.EnumerateFiles(reportsDir, "*.analysis.json", SearchOption.TopDirectoryOnly)
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList()
            : [];
        if (distinctFiles.Count == 0) return AnalysisErrors.NoReportsFound(fullPath);

        var loaded = new List<SessionAnalysisReport>(distinctFiles.Count);
        foreach (var file in distinctFiles)
        {
            var itemRes = await DeserializeReportFileAsync(file, cancellationToken);
            if (!itemRes.IsSuccess) return itemRes.Error!;
            loaded.Add(itemRes.Value);
        }
        return loaded;
    }

    public async Task<Result<SavedAnalysisFiles>> SaveReportToWebAppDirectoryAsync(
        string webAppDirectory, string rawReportJson, string? rawMarkdown = null, CancellationToken cancellationToken = default, string sourceLabel = "POST /api/analysis")
    {
        if (string.IsNullOrWhiteSpace(webAppDirectory) || !Directory.Exists(webAppDirectory))
            return AnalysisErrors.WebAppOrReportNotFound(webAppDirectory);

        var label = string.IsNullOrWhiteSpace(sourceLabel) ? "analysis.json" : sourceLabel.Trim();
        var parsedRes = ParseAndValidateReport(rawReportJson, label);
        if (!parsedRes.IsSuccess) return parsedRes.Error!;
        var parsed = parsedRes.Value;

        var reportsDir = Path.Combine(Path.GetFullPath(webAppDirectory), "reports");
        Directory.CreateDirectory(reportsDir);

        var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd_HHmmss_fff");
        var safeId = parsed.WorkspaceId;
        foreach (var ch in Path.GetInvalidFileNameChars()) safeId = safeId.Replace(ch, '_');

        var jsonPath = Path.Combine(reportsDir, $"{safeId}_analysis_{stamp}.analysis.json");
        var mdPath = Path.Combine(reportsDir, $"{safeId}_analysis_{stamp}.analysis.md");
        await File.WriteAllTextAsync(jsonPath, JsonSerializer.Serialize(parsed, JsonOptions), cancellationToken);
        // Canonical Markdown rendering always originates from the validated v1.0 report unless an explicit override is supplied.
        await File.WriteAllTextAsync(mdPath, string.IsNullOrWhiteSpace(rawMarkdown) ? parsed.ToMarkdownReport(questionKindCatalog) : rawMarkdown, cancellationToken);
        return new SavedAnalysisFiles(jsonPath, mdPath, parsed);
    }

    public async Task<Result<IReadOnlyList<DiscoveredWebAppDto>>> DiscoverWebAppsAsync(
        string directory,
        CancellationToken cancellationToken = default)
    {
        var fullRoot = string.IsNullOrWhiteSpace(directory)
            ? workingDirectoryProvider.GetCurrentDirectory()
            : workingDirectoryProvider.NormalizeDirectoryPath(directory.Trim());

        if (!Directory.Exists(fullRoot))
        {
            return Array.Empty<DiscoveredWebAppDto>();
        }

        var candidates = new List<string>();
        if (IsCompiledWebAppDirectory(fullRoot))
        {
            candidates.Add(fullRoot);
        }

        foreach (var sub in Directory.EnumerateDirectories(fullRoot, "*", SearchOption.TopDirectoryOnly))
        {
            var folderName = Path.GetFileName(sub);
            if (string.IsNullOrWhiteSpace(folderName) || folderName.StartsWith('.'))
            {
                continue;
            }

            if (IsCompiledWebAppDirectory(sub))
            {
                candidates.Add(sub);
            }
        }

        var discovered = new List<DiscoveredWebAppDto>(candidates.Count);
        foreach (var bundleDir in candidates.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            var reportsDir = Path.Combine(bundleDir, "reports");
            var candidateReportFiles = Directory.Exists(reportsDir)
                ? Directory.EnumerateFiles(reportsDir, "*.analysis.json", SearchOption.TopDirectoryOnly)
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                    .ToList()
                : [];

            var reportCount = 0;
            string? latestCompletedAtUtc = null;

            foreach (var rf in candidateReportFiles)
            {
                var itemRes = await DeserializeReportFileAsync(rf, cancellationToken);
                if (!itemRes.IsSuccess)
                    continue;

                reportCount++;
                if (!string.IsNullOrWhiteSpace(itemRes.Value.CompletedAtUtc) &&
                    (latestCompletedAtUtc is null || string.CompareOrdinal(itemRes.Value.CompletedAtUtc, latestCompletedAtUtc) > 0))
                {
                    latestCompletedAtUtc = itemRes.Value.CompletedAtUtc;
                }
            }

            var displayName = Path.GetFileName(bundleDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            discovered.Add(new DiscoveredWebAppDto(bundleDir, string.IsNullOrWhiteSpace(displayName) ? bundleDir : displayName, reportCount, latestCompletedAtUtc));
        }

        return discovered;
    }

    private static bool IsCompiledWebAppDirectory(string directoryPath) =>
        File.Exists(Path.Combine(directoryPath, "index.html")) &&
        File.Exists(Path.Combine(directoryPath, "app.js"));

    private async Task<Result<SessionAnalysisReport>> DeserializeReportFileAsync(string filePath, CancellationToken cancellationToken)
    {
        try
        {
            var text = await File.ReadAllTextAsync(filePath, cancellationToken);
            return ParseAndValidateReportCore(text, filePath, allowEmptySlides: true);
        }
        catch (IOException ex)
        {
            return AnalysisErrors.InvalidReportFormat(filePath, ex.Message);
        }
    }

    private const int MaxFlashcardRatingCount = 1_000_000;

    private static readonly DateTimeOffset MinValidTimestampUtc = new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly HashSet<string> ValidFlashcardRatings = new(StringComparer.OrdinalIgnoreCase)
    {
        "again", "hard", "good", "easy", "known", "needsReview"
    };

    private bool IsValidReport(SessionAnalysisReport? r, bool allowEmptySlides, out string reason)
    {
        if (r is null ||
            !string.Equals(r.SchemaVersion?.Trim(), SessionAnalysisReport.CurrentSchemaVersion, StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(r.WorkspaceId) ||
            r.Summary is null ||
            r.Summary.FlashcardRatings is null ||
            r.Slides is null ||
            !SessionModes.IsValid(r.SessionMode))
        {
            reason = $"Missing or invalid schemaVersion ('{SessionAnalysisReport.CurrentSchemaVersion}'), workspaceId, summary (with flashcardRatings), slides, or sessionMode fields.";
            return false;
        }

        if (!allowEmptySlides && r.Slides.Count == 0)
        {
            reason = "Report must contain at least one slide in 'slides[]'.";
            return false;
        }

        var wsIdCheck = SessionIdValidator.Validate(r.WorkspaceId.Trim());
        if (!wsIdCheck.IsSuccess)
        {
            reason = $"Invalid workspaceId '{r.WorkspaceId}': {wsIdCheck.Error!.Description}";
            return false;
        }

        var maxValidTimestampUtc = DateTimeOffset.UtcNow.AddDays(1);
        if (!string.IsNullOrWhiteSpace(r.CompletedAtUtc))
        {
            if (!DateTimeOffset.TryParse(r.CompletedAtUtc.Trim(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var completedDt))
            {
                reason = $"Invalid completedAtUtc timestamp '{r.CompletedAtUtc}'. Expected an ISO-8601 UTC timestamp.";
                return false;
            }
            var completedUtc = completedDt.ToUniversalTime();
            if (completedUtc < MinValidTimestampUtc || completedUtc > maxValidTimestampUtc)
            {
                reason = $"completedAtUtc timestamp '{r.CompletedAtUtc}' is out of valid bounds (must be between 2020-01-01T00:00:00Z and current UTC time + 1 day).";
                return false;
            }
        }

        if (!string.IsNullOrWhiteSpace(r.StartedAtUtc))
        {
            if (!DateTimeOffset.TryParse(r.StartedAtUtc.Trim(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var startedDt))
            {
                reason = $"Invalid startedAtUtc timestamp '{r.StartedAtUtc}'. Expected an ISO-8601 UTC timestamp.";
                return false;
            }
            var startedUtc = startedDt.ToUniversalTime();
            if (startedUtc < MinValidTimestampUtc || startedUtc > maxValidTimestampUtc)
            {
                reason = $"startedAtUtc timestamp '{r.StartedAtUtc}' is out of valid bounds (must be between 2020-01-01T00:00:00Z and current UTC time + 1 day).";
                return false;
            }
        }

        if (r.TotalDurationMs < 0 || r.IdlePausedMs < 0)
        {
            reason = "totalDurationMs and idlePausedMs must be non-negative.";
            return false;
        }

        var sum = r.Summary;
        if (sum.TotalSlides < 0 || sum.GradedTotal < 0 ||
            sum.GradedCorrectFirstTry < 0 || sum.GradedCorrectFinal < 0 ||
            sum.FlashcardTotal < 0 || sum.ArticleSlidesViewed < 0 ||
            !double.IsFinite(sum.GradedAccuracyPercent) ||
            sum.GradedAccuracyPercent is < 0 or > 100)
        {
            reason = "summary contains negative counts or an out-of-range gradedAccuracyPercent (must be 0..100).";
            return false;
        }

        var fr = sum.FlashcardRatings;
        if (fr.Again is < 0 or > MaxFlashcardRatingCount ||
            fr.Hard is < 0 or > MaxFlashcardRatingCount ||
            fr.Good is < 0 or > MaxFlashcardRatingCount ||
            fr.Easy is < 0 or > MaxFlashcardRatingCount)
        {
            reason = $"summary.flashcardRatings values must be within [0..{MaxFlashcardRatingCount}].";
            return false;
        }

        for (int i = 0; i < r.Slides.Count; i++)
        {
            var slide = r.Slides[i];
            if (slide is null)
            {
                reason = $"slides[{i}] cannot be null.";
                return false;
            }

            var slideKind = slide.Kind?.Trim();
            if (string.IsNullOrWhiteSpace(slideKind) ||
                (!string.Equals(slideKind, "article", StringComparison.OrdinalIgnoreCase) &&
                 !questionKindCatalog.IsQuestionKind(slideKind)))
            {
                reason = $"slides[{i}].kind '{slide.Kind}' is not a supported slide kind.";
                return false;
            }

            if (!string.IsNullOrWhiteSpace(slide.FlashcardRating) &&
                !ValidFlashcardRatings.Contains(slide.FlashcardRating.Trim()))
            {
                reason = $"slides[{i}].flashcardRating '{slide.FlashcardRating}' is invalid. Expected one of: again, hard, good, easy, known, needsReview.";
                return false;
            }

            if (slide.SlideIndex < 0 || slide.ActiveTimeSpentMs < 0 || slide.VisitedCount < 0 || slide.IdlePausedMs < 0 ||
                slide.CheckAttempts is < 0 || slide.FlipCount is < 0)
            {
                reason = $"slides[{i}] contains negative index, timing, or attempt counts.";
                return false;
            }

            if (!string.IsNullOrWhiteSpace(slide.SourceWorkspaceId) &&
                !SessionIdValidator.Validate(slide.SourceWorkspaceId.Trim()).IsSuccess)
            {
                reason = $"slides[{i}].sourceWorkspaceId '{slide.SourceWorkspaceId}' is not a valid session ID.";
                return false;
            }

            if (slide.SubItemResults is not null)
            {
                for (int j = 0; j < slide.SubItemResults.Count; j++)
                {
                    var sub = slide.SubItemResults[j];
                    if (sub is null || string.IsNullOrWhiteSpace(sub.SubItemId))
                    {
                        reason = $"slides[{i}].subItemResults[{j}] is missing required non-empty 'subItemId' (use '{{subItemId, label?, passed, selectedValue?}}').";
                        return false;
                    }
                }
            }
        }

        reason = string.Empty;
        return true;
    }
}
