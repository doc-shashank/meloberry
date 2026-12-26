using System.Globalization;
using System.Text.Json;
using Meloberry.Application.Analytics;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.Analytics.SpacedRepetition;
using Meloberry.Domain.Kernel;

namespace Meloberry.Gui.Bridge.Controllers;

public sealed class AnalyticsRpcController(
    GetAnalyticsDashboardHandler dashboardHandler,
    ManageExamTargetsHandler examTargetsHandler,
    HydrateReviewInsightsWorkflow insightsWorkflow,
    AnalyzeWebAppHandler analyzeHandler,
    IWorkspaceRepository workspaceRepository,
    ITaxonomyRegistryStore? taxonomyRegistryStore = null) : IRpcController
{
    public static readonly IReadOnlyList<string> SupportedMethods =
    [
        "analytics.dashboard",
        "analytics.insights",
        "analytics.ingestReport",
        "analytics.ingestFolder",
        "analytics.examTarget.set",
        "analytics.examTarget.delete",
        "analytics.leechThreshold.set"
    ];

    public async Task<Result<object?>> InvokeAsync(string method, JsonElement? parameters, CancellationToken cancellationToken)
    {
        switch (method.ToLowerInvariant())
        {
            case "analytics.dashboard":
                return await HandleDashboardAsync(parameters, cancellationToken);

            case "analytics.insights":
            {
                var wsFilter = RpcParams.GetString(parameters, "workspaceId");
                var subjectFilter = RpcParams.GetString(parameters, "subject");
                var topicFilter = RpcParams.GetString(parameters, "topic");
                int top = RpcParams.GetNullableInt(parameters, "top") ?? 25;
                bool leechesOnly = RpcParams.GetBool(parameters, "leechesOnly");
                var allWorkspaces = await workspaceRepository.ListWorkspacesAsync(directoryFilter: null, includeAll: true, cancellationToken);
                var wsIdsFilter = ResolveTaxonomyWorkspaceFilter(wsFilter, subjectFilter, topicFilter, allWorkspaces);
                return RpcParams.Box(await insightsWorkflow.HandleAsync(
                    new HydrateReviewInsightsQuery(wsFilter, top, leechesOnly, wsIdsFilter),
                    cancellationToken));
            }

            case "analytics.ingestreport":
                return await HandleIngestReportAsync(parameters, cancellationToken);

            case "analytics.ingestfolder":
                return await HandleIngestFolderAsync(parameters, cancellationToken);

            case "analytics.examtarget.set":
                return await HandleSetExamTargetAsync(parameters, cancellationToken);

            case "analytics.examtarget.delete":
            {
                var wsId = RpcParams.GetString(parameters, "workspaceId");
                if (string.IsNullOrWhiteSpace(wsId))
                    return RpcParams.MissingParam("workspaceId");

                var res = await examTargetsHandler.DeleteAsync(new DeleteExamTargetCommand(wsId), cancellationToken);
                return res.IsSuccess
                    ? Result<object?>.Success(new { workspaceId = wsId.Trim(), deleted = res.Value })
                    : Result<object?>.Failure(res.Error!);
            }

            case "analytics.leechthreshold.set":
            {
                int threshold = RpcParams.GetNullableInt(parameters, "leechThreshold") ?? ReviewCardState.DefaultLeechThreshold;
                var res = await examTargetsHandler.UpdateLeechThresholdAsync(
                    new UpdateLeechThresholdCommand(threshold),
                    cancellationToken);
                return res.IsSuccess
                    ? Result<object?>.Success(new { leechThreshold = Math.Clamp(threshold, 1, 50), activeLeechCount = res.Value })
                    : Result<object?>.Failure(res.Error!);
            }

            default:
                return new Error("Rpc.MethodNotFound", $"Unsupported analytics method '{method}'.", ErrorType.NotFound);
        }
    }

    private async Task<Result<object?>> HandleDashboardAsync(JsonElement? parameters, CancellationToken ct)
    {
        var wsId = RpcParams.GetString(parameters, "workspaceId");
        var subjectFilter = RpcParams.GetString(parameters, "subject");
        var topicFilter = RpcParams.GetString(parameters, "topic");
        var windowDays = RpcParams.GetNullableInt(parameters, "windowDays");
        if (!RpcParams.TryGetProperty(parameters, "windowDays", out _))
            windowDays = 30;
        int leechThreshold = RpcParams.GetNullableInt(parameters, "leechThreshold") ?? ReviewCardState.DefaultLeechThreshold;

        var allWorkspaces = await workspaceRepository.ListWorkspacesAsync(directoryFilter: null, includeAll: true, ct);
        var wsIdsFilter = ResolveTaxonomyWorkspaceFilter(wsId, subjectFilter, topicFilter, allWorkspaces);

        var dashRes = await dashboardHandler.HandleAsync(
            new GetAnalyticsDashboardQuery(wsId, windowDays, AsOfUtc: null, LeechThreshold: leechThreshold, WorkspaceIdsFilter: wsIdsFilter),
            ct);
        if (!dashRes.IsSuccess)
            return Result<object?>.Failure(dashRes.Error!);

        var dash = dashRes.Value;
        var wsById = new Dictionary<string, WorkspaceListItem>(StringComparer.Ordinal);
        foreach (var w in allWorkspaces)
        {
            if (!string.IsNullOrWhiteSpace(w.Id))
                wsById[w.Id] = w;
        }

        var workspaceOptions = dash.TrackedWorkspaceIds
            .Concat(allWorkspaces.Select(w => w.Id))
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(id => wsById.TryGetValue(id, out var w) && !string.IsNullOrWhiteSpace(w.Title) ? w.Title! : id, StringComparer.OrdinalIgnoreCase)
            .Select(id =>
            {
                wsById.TryGetValue(id, out var w);
                return new
                {
                    id,
                    title = !string.IsNullOrWhiteSpace(w?.Title) ? w!.Title! : id,
                    subject = w?.Subject ?? string.Empty,
                    topic = w?.Topic ?? string.Empty
                };
            })
            .ToList();

        // Build Subject -> Topic taxonomy options from registry + workspace catalog
        var registeredSubjects = taxonomyRegistryStore is not null
            ? await taxonomyRegistryStore.ListTaxonomyAsync(cancellationToken: ct)
            : [];
        var taxonomyMap = new Dictionary<string, (string Name, HashSet<string> Topics)>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in registeredSubjects)
        {
            if (!taxonomyMap.TryGetValue(s.Name, out var bucket))
            {
                bucket = (s.Name, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                taxonomyMap[s.Name] = bucket;
            }
            foreach (var t in s.Topics)
                bucket.Topics.Add(t.Name);
        }
        foreach (var w in allWorkspaces)
        {
            if (string.IsNullOrWhiteSpace(w.Subject)) continue;
            if (!taxonomyMap.TryGetValue(w.Subject, out var bucket))
            {
                bucket = (w.Subject, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                taxonomyMap[w.Subject] = bucket;
            }
            if (!string.IsNullOrWhiteSpace(w.Topic))
                bucket.Topics.Add(w.Topic);
        }
        var taxonomyOptions = taxonomyMap.Values
            .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .Select(s => new
            {
                subject = s.Name,
                topics = s.Topics.OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList()
            })
            .ToList();

        // Roll up Subject -> Topic Mastery from TopicMastery entries enriched with workspace Subject/Topic
        var subjectMastery = dash.TopicMastery
            .GroupBy(tm =>
            {
                var subj = wsById.TryGetValue(tm.WorkspaceId, out var w) && !string.IsNullOrWhiteSpace(w.Subject)
                    ? w.Subject
                    : "Uncategorized";
                return subj;
            }, StringComparer.OrdinalIgnoreCase)
            .Select(sg =>
            {
                var subjectName = sg.Key;
                var topics = sg
                    .GroupBy(tm =>
                    {
                        var top = wsById.TryGetValue(tm.WorkspaceId, out var w) && !string.IsNullOrWhiteSpace(w.Topic)
                            ? w.Topic
                            : (!string.IsNullOrWhiteSpace(tm.TopicTitle) ? tm.TopicTitle : "General");
                        return top;
                    }, StringComparer.OrdinalIgnoreCase)
                    .Select(tg =>
                    {
                        int cards = tg.Sum(x => x.CardCount);
                        int mastered = tg.Sum(x => x.MasteredCount);
                        int due = tg.Sum(x => x.DueCount);
                        int leeches = tg.Sum(x => x.LeechCount);
                        double pct = cards > 0 ? Math.Round((mastered * 100.0) / cards, 1) : 0.0;
                        double avgMult = cards > 0
                            ? Math.Round(tg.Sum(x => x.AvgMultiplier * x.CardCount) / cards, 2)
                            : ReviewCardState.DefaultMultiplier;
                        return new
                        {
                            subject = subjectName,
                            topic = tg.Key,
                            cardCount = cards,
                            masteredCount = mastered,
                            dueCount = due,
                            leechCount = leeches,
                            masteryPercent = pct,
                            avgMultiplier = avgMult,
                            sessionCount = tg.Select(x => x.WorkspaceId).Distinct(StringComparer.Ordinal).Count()
                        };
                    })
                    .OrderBy(t => t.masteryPercent)
                    .ThenByDescending(t => t.dueCount)
                    .ThenBy(t => t.topic, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                int totalCards = topics.Sum(t => t.cardCount);
                int totalMastered = topics.Sum(t => t.masteredCount);
                int totalDue = topics.Sum(t => t.dueCount);
                int totalLeeches = topics.Sum(t => t.leechCount);
                double subjPct = totalCards > 0 ? Math.Round((totalMastered * 100.0) / totalCards, 1) : 0.0;
                double subjMult = totalCards > 0
                    ? Math.Round(topics.Sum(t => t.avgMultiplier * t.cardCount) / totalCards, 2)
                    : ReviewCardState.DefaultMultiplier;

                return new
                {
                    subject = subjectName,
                    cardCount = totalCards,
                    masteredCount = totalMastered,
                    dueCount = totalDue,
                    leechCount = totalLeeches,
                    masteryPercent = subjPct,
                    avgMultiplier = subjMult,
                    topicCount = topics.Count,
                    topics
                };
            })
            .OrderBy(s => s.masteryPercent)
            .ThenByDescending(s => s.dueCount)
            .ThenBy(s => s.subject, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return Result<object?>.Success(new
        {
            dash.WorkspaceFilter,
            subjectFilter = string.IsNullOrWhiteSpace(subjectFilter) ? null : subjectFilter.Trim(),
            topicFilter = string.IsNullOrWhiteSpace(topicFilter) ? null : topicFilter.Trim(),
            dash.WindowDays,
            dash.LeechThreshold,
            dash.Kpis,
            dash.Forecast14Days,
            dash.AccuracyTrend,
            dash.TopicMastery,
            subjectMastery,
            dash.WeakCards,
            dash.ExamTargets,
            dash.RecentSessions,
            dash.TrackedWorkspaceIds,
            workspaceOptions,
            taxonomyOptions
        });
    }

    internal static IReadOnlyList<string>? ResolveTaxonomyWorkspaceFilter(
        string? workspaceId,
        string? subject,
        string? topic,
        IReadOnlyList<WorkspaceListItem> allWorkspaces)
    {
        if (!string.IsNullOrWhiteSpace(workspaceId))
            return null;

        bool hasSubject = !string.IsNullOrWhiteSpace(subject);
        bool hasTopic = !string.IsNullOrWhiteSpace(topic);
        if (!hasSubject && !hasTopic)
            return null;

        string? subjKey = hasSubject ? TaxonomyNameValidator.NormalizeKey(subject!) : null;
        string? topKey = hasTopic ? TaxonomyNameValidator.NormalizeKey(topic!) : null;

        var matched = new List<string>();
        foreach (var w in allWorkspaces)
        {
            if (subjKey is not null && !string.Equals(TaxonomyNameValidator.NormalizeKey(w.Subject), subjKey, StringComparison.Ordinal))
                continue;
            if (topKey is not null && !string.Equals(TaxonomyNameValidator.NormalizeKey(w.Topic), topKey, StringComparison.Ordinal))
                continue;
            matched.Add(w.Id);
        }

        return matched;
    }

    private async Task<Result<object?>> HandleIngestReportAsync(JsonElement? parameters, CancellationToken ct)
    {
        var filePath = RpcParams.GetString(parameters, "filePath");
        var inlineJson = RpcParams.GetRawJsonOrString(parameters, "inlineJson");
        var sourceOrigin = RpcParams.GetString(parameters, "sourceOrigin") ?? "studio-import";
        bool updateScheduleOnCram = RpcParams.GetBool(parameters, "updateScheduleOnCram");

        if (string.IsNullOrWhiteSpace(filePath) && string.IsNullOrWhiteSpace(inlineJson))
            return new Error("Analytics.MissingPayload", "Provide either 'filePath' or 'inlineJson' to ingest a report.", ErrorType.Validation);

        var res = await analyzeHandler.IngestStandaloneAsync(
            new IngestStandaloneReportCommand(filePath, inlineJson, sourceOrigin, updateScheduleOnCram),
            ct);
        if (!res.IsSuccess)
            return Result<object?>.Failure(res.Error!);

        var v = res.Value;
        return Result<object?>.Success(new
        {
            workspaceId = v.Report.WorkspaceId,
            title = v.Report.Title,
            completedAtUtc = v.Report.CompletedAtUtc,
            sessionMode = v.Report.SessionMode,
            alreadyIngested = v.ScheduleResult?.AlreadyIngested ?? false,
            cardsUpdated = v.ScheduleResult?.CardsUpdated ?? 0,
            slidesSkipped = v.ScheduleResult?.SlidesSkipped ?? 0,
            reconciledRefKeys = v.ScheduleResult?.ReconciledRefKeys ?? 0,
            scheduleModified = v.ScheduleResult?.ScheduleModified ?? false
        });
    }

    private async Task<Result<object?>> HandleIngestFolderAsync(JsonElement? parameters, CancellationToken ct)
    {
        var folderPath = RpcParams.GetString(parameters, "folderPath");
        if (string.IsNullOrWhiteSpace(folderPath))
            return RpcParams.MissingParam("folderPath");

        var fullFolder = Path.GetFullPath(folderPath.Trim());
        if (!Directory.Exists(fullFolder))
            return new Error("Analytics.FolderNotFound", $"Import folder '{folderPath}' does not exist.", ErrorType.NotFound);

        bool updateScheduleOnCram = RpcParams.GetBool(parameters, "updateScheduleOnCram");
        var candidateFiles = new List<string>();
        candidateFiles.AddRange(Directory.EnumerateFiles(fullFolder, "*.analysis.json", SearchOption.TopDirectoryOnly));
        var reportsSub = Path.Combine(fullFolder, "reports");
        if (Directory.Exists(reportsSub))
            candidateFiles.AddRange(Directory.EnumerateFiles(reportsSub, "*.analysis.json", SearchOption.TopDirectoryOnly));

        var distinctFiles = candidateFiles
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();

        int imported = 0;
        int duplicates = 0;
        int failed = 0;
        int totalCardsUpdated = 0;
        var items = new List<object>(distinctFiles.Count);

        foreach (var file in distinctFiles)
        {
            var res = await analyzeHandler.IngestStandaloneAsync(
                new IngestStandaloneReportCommand(file, InlineJson: null, SourceOrigin: "watched-folder", UpdateScheduleOnCram: updateScheduleOnCram),
                ct);
            if (!res.IsSuccess)
            {
                failed++;
                items.Add(new { fileName = Path.GetFileName(file), status = "failed", error = res.Error!.Description });
                continue;
            }

            bool dup = res.Value.ScheduleResult?.AlreadyIngested == true;
            int cardsUpdated = res.Value.ScheduleResult?.CardsUpdated ?? 0;
            if (dup)
            {
                duplicates++;
            }
            else
            {
                imported++;
                totalCardsUpdated += cardsUpdated;
            }

            items.Add(new
            {
                fileName = Path.GetFileName(file),
                status = dup ? "duplicate" : "imported",
                workspaceId = res.Value.Report.WorkspaceId,
                cardsUpdated
            });
        }

        return Result<object?>.Success(new
        {
            folderPath = fullFolder,
            scannedFiles = distinctFiles.Count,
            importedCount = imported,
            duplicateCount = duplicates,
            failedCount = failed,
            totalCardsUpdated,
            items
        });
    }

    private async Task<Result<object?>> HandleSetExamTargetAsync(JsonElement? parameters, CancellationToken ct)
    {
        var wsId = RpcParams.GetString(parameters, "workspaceId");
        var examName = RpcParams.GetString(parameters, "examName");
        var rawDate = RpcParams.GetString(parameters, "targetDateUtc");
        int dailyCap = RpcParams.GetNullableInt(parameters, "dailyCap") ?? 40;

        if (string.IsNullOrWhiteSpace(wsId)) return RpcParams.MissingParam("workspaceId");
        if (string.IsNullOrWhiteSpace(examName)) return RpcParams.MissingParam("examName");
        if (string.IsNullOrWhiteSpace(rawDate)) return RpcParams.MissingParam("targetDateUtc");

        if (!DateTimeOffset.TryParse(rawDate.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsedDate))
            return new Error("Analytics.InvalidDate", $"Invalid target exam date '{rawDate}'. Use YYYY-MM-DD or ISO-8601 format.", ErrorType.Validation);

        return RpcParams.Box(await examTargetsHandler.SetAsync(
            new SetExamTargetCommand(wsId, examName, parsedDate, dailyCap),
            ct));
    }
}
