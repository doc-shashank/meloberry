using System.Globalization;
using System.Text;
using System.Text.Json;
using Meloberry.Application.Kernel;
using Meloberry.Domain.Analytics;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Analytics;

public sealed record AnalyzeWebAppQuery(string WebAppOrReportPath, bool IncludeAllRuns = false);

public sealed record IngestAnalysisCommand(
    string WebAppDirectory,
    string? SourceFilePath = null,
    string? InlineJson = null,
    bool UpdateScheduleOnCram = false);

public sealed record IngestStandaloneReportCommand(
    string? SourceFilePath = null,
    string? InlineJson = null,
    string? SourceOrigin = null,
    bool UpdateScheduleOnCram = false);

public sealed record IngestStandaloneReportResponse(
    SessionAnalysisReport Report,
    RecordAnalysisToScheduleResponse? ScheduleResult);

public sealed record AnalyzeWebAppResponse(
    string TargetPath,
    int TotalRunsFound,
    SessionAnalysisReport LatestReport,
    IReadOnlyList<SessionAnalysisReport> ReportsAnalyzed,
    string MarkdownSummary);

public sealed class AnalyzeWebAppHandler(
    IAnalysisReportStore reportStore,
    IQuestionKindCatalog questionKindCatalog,
    RecordAnalysisToScheduleHandler? reviewRecorder = null,
    IWorkingDirectoryProvider? workingDirectoryProvider = null)
{
    public async Task<Result<SavedAnalysisFiles>> IngestAsync(
        IngestAnalysisCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (string.IsNullOrWhiteSpace(command.WebAppDirectory))
        {
            return new Error("Analytics.MissingPath", "Target WebApp directory is required.", ErrorType.Validation);
        }

        var trimmedWebDir = command.WebAppDirectory.Trim();
        if (workingDirectoryProvider is not null && !workingDirectoryProvider.DirectoryExists(trimmedWebDir))
        {
            return AnalysisErrors.WebAppOrReportNotFound(command.WebAppDirectory);
        }

        var fullWebDir = workingDirectoryProvider is not null
            ? workingDirectoryProvider.ResolvePath(trimmedWebDir)
            : Path.GetFullPath(trimmedWebDir);
        if (!Directory.Exists(fullWebDir))
        {
            return AnalysisErrors.WebAppOrReportNotFound(command.WebAppDirectory);
        }

        var payloadRes = await LoadRawJsonAsync(command.SourceFilePath, command.InlineJson, cancellationToken);
        if (!payloadRes.IsSuccess) return payloadRes.Error!;

        var sourceLabel = string.IsNullOrWhiteSpace(command.SourceFilePath) ? "-" : command.SourceFilePath.Trim();
        var savedRes = await reportStore.SaveReportToWebAppDirectoryAsync(fullWebDir, payloadRes.Value, null, cancellationToken, sourceLabel);
        if (!savedRes.IsSuccess) return savedRes.Error!;

        if (reviewRecorder is not null)
        {
            var rec = await reviewRecorder.HandleAsync(
                new RecordAnalysisToScheduleCommand(savedRes.Value.Report, UpdateScheduleOnCram: command.UpdateScheduleOnCram),
                cancellationToken);
            if (!rec.IsSuccess) return rec.Error!;
            return savedRes.Value with { ScheduleResult = rec.Value };
        }

        return savedRes;
    }

    public async Task<Result<IngestStandaloneReportResponse>> IngestStandaloneAsync(
        IngestStandaloneReportCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var payloadRes = await LoadRawJsonAsync(command.SourceFilePath, command.InlineJson, cancellationToken);
        if (!payloadRes.IsSuccess) return payloadRes.Error!;

        var parseRes = reportStore.ParseAndValidateReport(payloadRes.Value, command.SourceFilePath ?? "standalone");
        if (!parseRes.IsSuccess) return parseRes.Error!;

        var report = parseRes.Value;
        if (!string.IsNullOrWhiteSpace(command.SourceOrigin) && string.IsNullOrWhiteSpace(report.SourceOrigin))
        {
            report = report with { SourceOrigin = command.SourceOrigin.Trim() };
        }

        RecordAnalysisToScheduleResponse? scheduleRes = null;
        if (reviewRecorder is not null)
        {
            var rec = await reviewRecorder.HandleAsync(
                new RecordAnalysisToScheduleCommand(report, UpdateScheduleOnCram: command.UpdateScheduleOnCram),
                cancellationToken);
            if (!rec.IsSuccess) return rec.Error!;
            scheduleRes = rec.Value;
        }

        return new IngestStandaloneReportResponse(report, scheduleRes);
    }

    public async Task<Result<AnalyzeWebAppResponse>> HandleAsync(
        AnalyzeWebAppQuery query,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query.WebAppOrReportPath))
            return new Error("Analytics.MissingPath", "Path to WebApp directory or analysis JSON file is required.", ErrorType.Validation);

        var resolvedTarget = workingDirectoryProvider is not null
            ? workingDirectoryProvider.ResolvePath(query.WebAppOrReportPath.Trim())
            : Path.GetFullPath(query.WebAppOrReportPath.Trim());

        var loadResult = await reportStore.LoadReportsAsync(resolvedTarget, cancellationToken);
        if (!loadResult.IsSuccess)
            return loadResult.Error!;

        var ordered = loadResult.Value
            .OrderByDescending(r => r.CompletedAtUtc, StringComparer.Ordinal)
            .ToList();

        var latest = ordered[0];
        var included = query.IncludeAllRuns ? ordered : [latest];

        var summaryMd = BuildMarkdownOutput(included, ordered.Count, questionKindCatalog);
        return new AnalyzeWebAppResponse(
            resolvedTarget,
            ordered.Count,
            latest,
            included,
            summaryMd);
    }

    private async Task<Result<string>> LoadRawJsonAsync(
        string? sourceFilePath,
        string? inlineJson,
        CancellationToken cancellationToken)
    {
        string rawInput;
        if (inlineJson is not null)
        {
            rawInput = inlineJson.TrimStart('\uFEFF').Trim();
        }
        else if (!string.IsNullOrWhiteSpace(sourceFilePath))
        {
            var loadedRes = await JsonInputLoader.ReadInlineOrFileAsync(
                sourceFilePath,
                cancellationToken,
                "File.NotFound",
                workingDirectoryProvider);
            if (!loadedRes.IsSuccess) return loadedRes.Error!;
            rawInput = loadedRes.Value;
        }
        else
        {
            return new Error("Analytics.MissingPayload", "Pass an analysis JSON file path or '-' for stdin.", ErrorType.Validation);
        }

        try
        {
            using var doc = JsonDocument.Parse(rawInput);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return AnalysisErrors.InvalidReportFormat(sourceFilePath ?? "-", "Analysis ingest payload must be a JSON object.");
            }
            return rawInput;
        }
        catch (JsonException ex)
        {
            return AnalysisErrors.InvalidReportFormat(sourceFilePath ?? "-", $"Invalid analysis JSON: {ex.Message}");
        }
    }

    private static string BuildMarkdownOutput(
        IReadOnlyList<SessionAnalysisReport> included,
        int totalRunsFound,
        IQuestionKindCatalog questionKindCatalog)
    {
        if (included.Count == 1)
            return included[0].ToMarkdownReport(questionKindCatalog);

        var sb = new StringBuilder();
        var gradedRuns = included.Where(r => r.Summary.GradedTotal > 0).ToList();
        string avgAccuracyText = gradedRuns.Count > 0
            ? $"{gradedRuns.Average(r => r.Summary.GradedAccuracyPercent).ToString("F1", CultureInfo.InvariantCulture)}%"
            : "N/A";
        double avgDurationSec = included.Average(r => r.TotalDurationMs / 1000.0);

        sb.AppendLine($"# Meloberry Aggregate Analysis ({included.Count} of {totalRunsFound} run(s))");
        sb.AppendLine();
        sb.AppendLine($"- **Workspace:** `{included[0].WorkspaceId}`");
        sb.AppendLine($"- **Average Graded Accuracy:** {avgAccuracyText}");
        sb.AppendLine($"- **Average Active Duration:** {avgDurationSec.ToString("F1", CultureInfo.InvariantCulture)}s");
        sb.AppendLine();

        var frequentWeak = included
            .SelectMany(r => r.WeakItemIds is { Count: > 0 } ? r.WeakItemIds : r.ComputeCanonicalWeakItemIds(questionKindCatalog))
            .GroupBy(id => id, StringComparer.Ordinal)
            .OrderByDescending(g => g.Count())
            .ToList();

        if (frequentWeak.Count > 0)
        {
            sb.AppendLine("## Recurring Weak Items");
            sb.AppendLine();
            foreach (var grp in frequentWeak)
                sb.AppendLine($"- `{grp.Key}` (flagged in {grp.Count()}/{included.Count} runs)");
            sb.AppendLine();
        }

        sb.AppendLine("## Latest Run Detail");
        sb.AppendLine();
        sb.AppendLine(included[0].ToMarkdownReport(questionKindCatalog));
        return sb.ToString().TrimEnd();
    }
}
