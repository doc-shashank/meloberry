using System.Text.Json;
using Meloberry.Application.Analytics;
using Meloberry.Application.Kernel;
using Meloberry.Application.Orchestration;
using Meloberry.Domain.Kernel;

namespace Meloberry.Gui.Bridge.Controllers;

public sealed class ReviewRpcController(
    GetDueReviewQueueHandler dueQueueHandler,
    BuildReviewDeckWorkflow buildReviewDeckWorkflow,
    BuildCramDeckWorkflow buildCramDeckWorkflow,
    OpenViewerTargetHandler openViewerTargetHandler,
    IStoragePathProvider storagePathProvider) : IRpcController
{
    public static readonly IReadOnlyList<string> SupportedMethods =
    [
        "review.status",
        "review.openDeck",
        "review.openCramDeck"
    ];

    public async Task<Result<object?>> InvokeAsync(string method, JsonElement? parameters, CancellationToken cancellationToken)
    {
        switch (method.ToLowerInvariant())
        {
            case "review.status":
            {
                int limit = RpcParams.GetNullableInt(parameters, "limit") ?? 30;
                var query = new GetDueReviewQueueQuery(
                    Limit: limit,
                    WorkspaceId: RpcParams.GetString(parameters, "workspaceId"),
                    QuestionKind: RpcParams.GetString(parameters, "questionKind"));
                return RpcParams.Box(await dueQueueHandler.HandleAsync(query, cancellationToken));
            }

            case "review.opendeck":
            {
                int limit = RpcParams.GetNullableInt(parameters, "limit") ?? 30;
                var reviewWebDir = Path.Combine(storagePathProvider.AppDataDirectory, "review_deck_web");
                var buildRes = await buildReviewDeckWorkflow.BuildWebAppAsync(
                    new BuildReviewDeckCommand(
                        Limit: limit,
                        WorkspaceId: RpcParams.GetString(parameters, "workspaceId"),
                        QuestionKind: RpcParams.GetString(parameters, "questionKind"),
                        OutputDirectory: reviewWebDir,
                        IncludeAllThemes: true,
                        PruneOrphans: RpcParams.GetBool(parameters, "pruneOrphans")),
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
                var cramWebDir = Path.Combine(storagePathProvider.AppDataDirectory, "cram_deck_web");
                var buildRes = await buildCramDeckWorkflow.BuildWebAppAsync(
                    new BuildCramDeckCommand(
                        Limit: limit,
                        WorkspaceId: RpcParams.GetString(parameters, "workspaceId"),
                        LeechesOnly: RpcParams.GetBool(parameters, "leechesOnly"),
                        OutputDirectory: cramWebDir,
                        IncludeAllThemes: true,
                        PruneOrphans: RpcParams.GetBool(parameters, "pruneOrphans")),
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

            default:
                return new Error("Rpc.MethodNotFound", $"Unsupported review method '{method}'.", ErrorType.NotFound);
        }
    }
}
