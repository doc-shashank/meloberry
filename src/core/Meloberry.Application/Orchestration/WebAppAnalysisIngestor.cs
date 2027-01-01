using Meloberry.Application.Analytics;
using Meloberry.Application.Kernel;
using Meloberry.Application.WebApp;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.Analytics;
using Meloberry.Domain.Analytics.SpacedRepetition;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Orchestration;

public sealed class WebAppAnalysisIngestor(
    IAnalysisReportStore reportStore,
    IQuestionKindCatalog questionKindCatalog,
    RecordAnalysisToScheduleHandler? reviewRecorder = null) : IWebAppAnalysisIngestor
{
    public async Task<Result<CapturedAnalysisResult>> SaveReportToWebAppDirectoryAsync(
        string webAppDirectory,
        string rawReportJson,
        string? rawMarkdown = null,
        CancellationToken cancellationToken = default)
    {
        var res = await reportStore.SaveReportToWebAppDirectoryAsync(webAppDirectory, rawReportJson, rawMarkdown, cancellationToken);
        if (!res.IsSuccess) return res.Error!;
        var saved = res.Value;
        if (reviewRecorder is not null)
        {
            await reviewRecorder.HandleAsync(new RecordAnalysisToScheduleCommand(saved.Report), cancellationToken);
        }
        return new CapturedAnalysisResult(
            saved.JsonPath,
            saved.MarkdownPath,
            saved.Report.ToMarkdownReport(questionKindCatalog),
            saved.Report);
    }
}

public sealed class ValidateAnalysisReportTargetsWorkflow(
    IAnalysisReportStore reportStore,
    IWorkspaceRepository workspaceRepository,
    IWorkingDirectoryProvider? workingDirectoryProvider = null)
{
    public async Task<Result> ValidateFileOrInlineAsync(
        string? sourceFilePath,
        string? inlineJson,
        CancellationToken cancellationToken = default)
    {
        string rawJson;
        if (inlineJson is not null)
        {
            rawJson = inlineJson.TrimStart('\uFEFF').Trim();
        }
        else if (!string.IsNullOrWhiteSpace(sourceFilePath))
        {
            var loaded = await JsonInputLoader.ReadInlineOrFileAsync(
                sourceFilePath,
                cancellationToken,
                "File.NotFound",
                workingDirectoryProvider);
            if (!loaded.IsSuccess) return loaded.Error!;
            rawJson = loaded.Value.TrimStart('\uFEFF').Trim();
        }
        else
        {
            return new Error("Analytics.MissingReportInput", "Analysis report JSON file path or stdin input is required.", ErrorType.Validation);
        }

        var parsedRes = reportStore.ParseAndValidateReport(rawJson, string.IsNullOrWhiteSpace(sourceFilePath) ? "-" : sourceFilePath.Trim());
        if (!parsedRes.IsSuccess)
            return parsedRes.Error!;

        return await ValidateReportTargetsAsync(parsedRes.Value, cancellationToken);
    }

    public async Task<Result> ValidateReportTargetsAsync(
        SessionAnalysisReport report,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(report);

        var reportWsId = report.WorkspaceId.Trim();
        var sessionCache = new Dictionary<string, StudySession?>(StringComparer.Ordinal);

        async Task<StudySession?> LoadSessionAsync(string wsId)
        {
            if (!sessionCache.TryGetValue(wsId, out var session))
            {
                var found = await workspaceRepository.FindSessionAsync(wsId, cancellationToken);
                session = found?.Session;
                sessionCache[wsId] = session;
            }
            return session;
        }

        var slides = report.Slides ?? [];
        bool allSlidesHaveExplicitSourceWorkspace = slides.Count > 0 &&
            slides.All(s => s is not null && !string.IsNullOrWhiteSpace(s.SourceWorkspaceId));

        if (!allSlidesHaveExplicitSourceWorkspace)
        {
            var rootSession = await LoadSessionAsync(reportWsId);
            if (rootSession is null)
                return SessionErrors.NotFound(reportWsId);
        }

        for (int i = 0; i < slides.Count; i++)
        {
            var slide = slides[i];
            if (slide is null)
                continue;

            var (targetWsId, targetQId, targetRefKey) = SlideOutcomeMapper.ResolveCardTarget(reportWsId, slide);
            if (string.IsNullOrWhiteSpace(targetWsId))
                return new Error("Analytics.InvalidReport", $"slides[{i}] is missing a target workspace ID.", ErrorType.Validation);

            var targetSession = await LoadSessionAsync(targetWsId);
            if (targetSession is null)
                return SessionErrors.NotFound(targetWsId);

            if (string.Equals(slide.Kind?.Trim(), "article", StringComparison.OrdinalIgnoreCase))
                continue;

            if (string.IsNullOrWhiteSpace(targetQId) || !SessionContainsQuestion(targetSession, targetQId, targetRefKey))
            {
                return new Error(
                    "Analytics.InvalidReport",
                    $"Slide '{slide.Id}' (slides[{i}]) does not match any question in session '{targetWsId}'.",
                    ErrorType.Validation);
            }
        }

        return Result.Success();
    }

    private static bool SessionContainsQuestion(StudySession session, string targetQId, string? targetRefKey)
    {
        foreach (var comp in session.Components)
        {
            if (!comp.SupportsQuestions || comp.Quiz is null)
                continue;

            foreach (var q in comp.Quiz.Questions)
            {
                if (string.Equals(q.Id, targetQId, StringComparison.OrdinalIgnoreCase))
                    return true;
                if (!string.IsNullOrWhiteSpace(q.RefKey) && string.Equals(q.RefKey, targetQId, StringComparison.OrdinalIgnoreCase))
                    return true;
                if (!string.IsNullOrWhiteSpace(targetRefKey) &&
                    ((!string.IsNullOrWhiteSpace(q.RefKey) && string.Equals(q.RefKey, targetRefKey, StringComparison.OrdinalIgnoreCase)) ||
                     string.Equals(q.Id, targetRefKey, StringComparison.OrdinalIgnoreCase)))
                    return true;
            }
        }
        return false;
    }
}
