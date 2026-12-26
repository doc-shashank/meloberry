using System.Text.Json;
using Meloberry.Application.Analytics;
using Meloberry.Application.Kernel;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.Kernel;

namespace Meloberry.Gui.Bridge.Controllers;

public sealed class ReviewRpcController(
    GetDueReviewQueueHandler dueQueueHandler,
    BuildReviewDeckWorkflow buildReviewDeckWorkflow,
    BuildCramDeckWorkflow buildCramDeckWorkflow,
    ReconcileRefKeyWorkflow reconcileRefKeyWorkflow,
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
        "review.reconcile"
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
                    var exportDir = RpcParams.GetString(parameters, "defaultExportDirectory")
                        ?? ShellRpcController.ResolveDefaultExportDirectory();
                    Directory.CreateDirectory(exportDir);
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
                foreach (var ws in allWorkspaces)
                {
                    totalReconciled += await reconcileRefKeyWorkflow.ReconcileWorkspaceAsync(ws.Id, null, cancellationToken);
                }

                return Result<object?>.Success(new
                {
                    reconciledCount = totalReconciled,
                    scannedWorkspaces = allWorkspaces.Count
                });
            }

            default:
                return new Error("Rpc.MethodNotFound", $"Unsupported review method '{method}'.", ErrorType.NotFound);
        }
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
