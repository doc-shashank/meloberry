using System.Text.Json;
using Meloberry.Application.Analytics;
using Meloberry.Application.Kernel;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.Analytics.SpacedRepetition;
using Meloberry.Domain.Kernel;

namespace Meloberry.Gui.Bridge.Controllers;

public sealed class ReviewRpcController(
    GetDueReviewQueueHandler dueQueueHandler,
    BuildReviewDeckWorkflow buildReviewDeckWorkflow,
    BuildCramDeckWorkflow buildCramDeckWorkflow,
    ReconcileRefKeyWorkflow reconcileRefKeyWorkflow,
    RecordReviewFeedbackHandler recordFeedbackHandler,
    ListReviewFeedbackHandler listFeedbackHandler,
    IWorkspaceRepository workspaceRepository,
    OpenViewerTargetHandler openViewerTargetHandler,
    IStoragePathProvider storagePathProvider) : IRpcController
{
    public static readonly IReadOnlyList<string> SupportedMethods =
    [
        "review.status",
        "review.openDeck",
        "review.openCramDeck",
        "review.exportDeck",
        "review.reconcile",
        "review.feedback.list",
        "review.feedback.add"
    ];

    public async Task<Result<object?>> InvokeAsync(string method, JsonElement? parameters, CancellationToken cancellationToken)
    {
        switch (method.ToLowerInvariant())
        {
            case "review.status":
            {
                int limit = RpcParams.GetNullableInt(parameters, "limit") ?? 30;
                var wsId = RpcParams.GetString(parameters, "workspaceId");
                var wsIdsFilter = await ResolveScopedWorkspacesAsync(wsId, parameters, cancellationToken);
                var query = new GetDueReviewQueueQuery(
                    Limit: limit,
                    WorkspaceId: wsId,
                    QuestionKind: RpcParams.GetString(parameters, "questionKind"),
                    WorkspaceIdsFilter: wsIdsFilter);
                return RpcParams.Box(await dueQueueHandler.HandleAsync(query, cancellationToken));
            }

            case "review.opendeck":
            {
                int limit = RpcParams.GetNullableInt(parameters, "limit") ?? 30;
                var wsId = RpcParams.GetString(parameters, "workspaceId");
                var wsIdsFilter = await ResolveScopedWorkspacesAsync(wsId, parameters, cancellationToken);
                var reviewWebDir = Path.Combine(storagePathProvider.AppDataDirectory, "review_deck_web");
                var buildRes = await buildReviewDeckWorkflow.BuildWebAppAsync(
                    new BuildReviewDeckCommand(
                        Limit: limit,
                        WorkspaceId: wsId,
                        QuestionKind: RpcParams.GetString(parameters, "questionKind"),
                        OutputDirectory: reviewWebDir,
                        IncludeAllThemes: true,
                        PruneOrphans: RpcParams.GetBool(parameters, "pruneOrphans"),
                        WorkspaceIdsFilter: wsIdsFilter),
                    cancellationToken);

                if (!buildRes.IsSuccess)
                    return Result<object?>.Failure(buildRes.Error!);

                var openRes = await openViewerTargetHandler.HandleAsync(
                    new OpenViewerTargetCommand(buildRes.Value.OutputDirectory),
                    cancellationToken);

                if (!openRes.IsSuccess)
                    return Result<object?>.Failure(openRes.Error!);

                var viewer = openRes.Value;
                return Result<object?>.Success(new
                {
                    url = viewer.Url,
                    title = buildRes.Value.Title,
                    targetKind = viewer.TargetKind,
                    sourcePath = viewer.SourcePath,
                    servedRootPath = viewer.ServedRootPath,
                    isEphemeral = viewer.IsEphemeral,
                    reviewSessionId = buildRes.Value.ReviewSessionId,
                    includedCount = buildRes.Value.IncludedCount,
                    sourceWorkspaceCount = buildRes.Value.SourceWorkspaceCount,
                    orphanedCount = buildRes.Value.OrphanedCount
                });
            }

            case "review.opencramdeck":
            {
                int limit = RpcParams.GetNullableInt(parameters, "limit") ?? 30;
                var wsId = RpcParams.GetString(parameters, "workspaceId");
                var wsIdsFilter = await ResolveScopedWorkspacesAsync(wsId, parameters, cancellationToken);
                var cramWebDir = Path.Combine(storagePathProvider.AppDataDirectory, "cram_deck_web");
                var buildRes = await buildCramDeckWorkflow.BuildWebAppAsync(
                    new BuildCramDeckCommand(
                        Limit: limit,
                        WorkspaceId: wsId,
                        LeechesOnly: RpcParams.GetBool(parameters, "leechesOnly"),
                        OutputDirectory: cramWebDir,
                        IncludeAllThemes: true,
                        PruneOrphans: RpcParams.GetBool(parameters, "pruneOrphans"),
                        WorkspaceIdsFilter: wsIdsFilter),
                    cancellationToken);

                if (!buildRes.IsSuccess)
                    return Result<object?>.Failure(buildRes.Error!);

                var openRes = await openViewerTargetHandler.HandleAsync(
                    new OpenViewerTargetCommand(buildRes.Value.OutputDirectory),
                    cancellationToken);

                if (!openRes.IsSuccess)
                    return Result<object?>.Failure(openRes.Error!);

                var viewer = openRes.Value;
                return Result<object?>.Success(new
                {
                    url = viewer.Url,
                    title = buildRes.Value.Title,
                    targetKind = viewer.TargetKind,
                    sourcePath = viewer.SourcePath,
                    servedRootPath = viewer.ServedRootPath,
                    isEphemeral = viewer.IsEphemeral,
                    reviewSessionId = buildRes.Value.ReviewSessionId,
                    includedCount = buildRes.Value.IncludedCount,
                    sourceWorkspaceCount = buildRes.Value.SourceWorkspaceCount,
                    orphanedCount = buildRes.Value.OrphanedCount,
                    sessionMode = "cram"
                });
            }

            case "review.exportdeck":
            {
                int limit = RpcParams.GetNullableInt(parameters, "limit") ?? 30;
                var wsId = RpcParams.GetString(parameters, "workspaceId");
                var wsIdsFilter = await ResolveScopedWorkspacesAsync(wsId, parameters, cancellationToken);
                var platform = RpcParams.GetString(parameters, "targetPlatform") ?? "android";
                var outputPath = RpcParams.GetString(parameters, "outputPath");
                if (string.IsNullOrWhiteSpace(outputPath))
                {
                    var rawExportDir = RpcParams.GetString(parameters, "defaultExportDirectory")
                        ?? ShellRpcController.ResolveDefaultExportDirectory();
                    var dirRes = GuiControllerHelpers.TryEnsureExportDirectory(rawExportDir);
                    if (!dirRes.IsSuccess) return dirRes.Error!;
                    var exportDir = dirRes.Value;
                    outputPath = Path.Combine(exportDir, $"review-deck-{DateTime.UtcNow:yyyyMMdd}.mbypkg");
                }

                var exportRes = await buildReviewDeckWorkflow.ExportPackageAsync(
                    new ExportReviewDeckCommand(
                        TargetPlatform: platform,
                        OutputPath: outputPath,
                        Limit: limit,
                        WorkspaceId: wsId,
                        QuestionKind: RpcParams.GetString(parameters, "questionKind"),
                        IncludeLayout: RpcParams.GetBool(parameters, "includeLayout", defaultValue: true),
                        PruneOrphans: RpcParams.GetBool(parameters, "pruneOrphans"),
                        WorkspaceIdsFilter: wsIdsFilter),
                    cancellationToken);
                return RpcParams.Box(exportRes);
            }

            case "review.reconcile":
            {
                var wsId = RpcParams.GetString(parameters, "workspaceId");
                if (!string.IsNullOrWhiteSpace(wsId))
                {
                    int reconciled = await reconcileRefKeyWorkflow.ReconcileWorkspaceAsync(wsId.Trim(), null, cancellationToken);
                    return Result<object?>.Success(new { reconciledCount = reconciled, scannedWorkspaces = 1 });
                }

                var allWorkspaces = await workspaceRepository.ListWorkspacesAsync(directoryFilter: null, includeAll: true, cancellationToken);
                int totalReconciled = 0;
                int scannedWorkspaces = 0;
                int skippedDamagedWorkspaces = 0;
                foreach (var ws in allWorkspaces)
                {
                    if (string.Equals(ws.Status, "Damaged", StringComparison.OrdinalIgnoreCase))
                    {
                        skippedDamagedWorkspaces++;
                        continue;
                    }

                    scannedWorkspaces++;
                    totalReconciled += await reconcileRefKeyWorkflow.ReconcileWorkspaceAsync(ws.Id, null, cancellationToken);
                }

                return Result<object?>.Success(new
                {
                    reconciledCount = totalReconciled,
                    scannedWorkspaces,
                    skippedDamagedWorkspaces
                });
            }

            case "review.feedback.list":
            {
                var wsId = RpcParams.GetString(parameters, "workspaceId");
                var qId = RpcParams.GetString(parameters, "questionId");
                int limit = RpcParams.GetNullableInt(parameters, "limit") ?? 25;
                return RpcParams.Box(await listFeedbackHandler.HandleAsync(new ListReviewFeedbackQuery(wsId, qId, limit), cancellationToken));
            }

            case "review.feedback.add":
            {
                var wsId = RpcParams.GetString(parameters, "workspaceId") ?? string.Empty;
                var qId = RpcParams.GetString(parameters, "questionId") ?? string.Empty;
                var critique = RpcParams.GetString(parameters, "critiqueMarkdown") ?? string.Empty;
                var refKey = RpcParams.GetString(parameters, "refKey");
                var source = RpcParams.GetString(parameters, "source") ?? "ai-agent";
                var recommendedAction = RpcParams.GetString(parameters, "recommendedAction");
                ReviewOutcome? suggestedOutcome = null;
                var rawOutcome = RpcParams.GetString(parameters, "suggestedOutcome");
                if (!string.IsNullOrWhiteSpace(rawOutcome) && Enum.TryParse<ReviewOutcome>(rawOutcome, ignoreCase: true, out var parsedOutcome))
                    suggestedOutcome = parsedOutcome;
                double? scorePercent = null;
                if (parameters is { ValueKind: JsonValueKind.Object } obj &&
                    obj.TryGetProperty("scorePercent", out var scoreEl) &&
                    scoreEl.ValueKind == JsonValueKind.Number &&
                    scoreEl.TryGetDouble(out var parsedScore))
                {
                    scorePercent = parsedScore;
                }
                IReadOnlyList<string>? matched = ReadStringList(parameters, "matchedKeyPoints");
                IReadOnlyList<string>? missed = ReadStringList(parameters, "missedKeyPoints");

                var res = await recordFeedbackHandler.HandleAsync(
                    new RecordReviewFeedbackCommand(
                        WorkspaceId: wsId,
                        QuestionId: qId,
                        CritiqueMarkdown: critique,
                        RefKey: refKey,
                        Source: source,
                        SuggestedOutcome: suggestedOutcome,
                        ScorePercent: scorePercent,
                        MatchedKeyPoints: matched,
                        MissedKeyPoints: missed,
                        RecommendedAction: recommendedAction),
                    cancellationToken);
                return RpcParams.Box(res);
            }

            default:
                return new Error("Rpc.MethodNotFound", $"Unsupported review method '{method}'.", ErrorType.NotFound);
        }
    }

    private static IReadOnlyList<string>? ReadStringList(JsonElement? parameters, string propertyName)
    {
        if (parameters is not { ValueKind: JsonValueKind.Object } obj ||
            !obj.TryGetProperty(propertyName, out var el) ||
            el.ValueKind != JsonValueKind.Array)
        {
            return null;
        }
        var list = new List<string>();
        foreach (var item in el.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                var s = item.GetString();
                if (!string.IsNullOrWhiteSpace(s))
                    list.Add(s.Trim());
            }
        }
        return list.Count > 0 ? list : null;
    }

    private async Task<IReadOnlyList<string>?> ResolveScopedWorkspacesAsync(
        string? workspaceId,
        JsonElement? parameters,
        CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(workspaceId))
            return null;

        var subject = RpcParams.GetString(parameters, "subject");
        var topic = RpcParams.GetString(parameters, "topic");
        if (string.IsNullOrWhiteSpace(subject) && string.IsNullOrWhiteSpace(topic))
            return null;

        var allWorkspaces = await workspaceRepository.ListWorkspacesAsync(directoryFilter: null, includeAll: true, ct);
        return AnalyticsRpcController.ResolveTaxonomyWorkspaceFilter(null, subject, topic, allWorkspaces);
    }
}
