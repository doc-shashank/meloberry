using System.Text.Json;
using Meloberry.Application.UseCases.Common;
using Meloberry.Application.UseCases.Diagnostics;
using Meloberry.Application.UseCases.Json;
using Meloberry.Application.UseCases.Quizzes;
using Meloberry.Domain.Common;

namespace Meloberry.Gui.Bridge.Controllers;

public sealed class WorkspaceRpcController(
    ListWorkspacesHandler listWorkspacesHandler,
    InspectEntityHandler inspectEntityHandler,
    ApplySpecHandler applySpecHandler,
    PatchEntityHandler patchEntityHandler,
    DeleteEntityHandler deleteEntityHandler,
    LintHandler lintHandler,
    ListAssetsHandler listAssetsHandler,
    AddAssetHandler addAssetHandler,
    PruneAssetsHandler pruneAssetsHandler,
    IActiveWorkspaceDirectory activeWorkspaceDirectory) : IRpcController
{
    public static readonly IReadOnlyList<string> SupportedMethods =
    [
        "workspace.list",
        "workspace.discoverWebApps",
        "workspace.get",
        "workspace.apply",
        "workspace.patch",
        "workspace.delete",
        "workspace.check",
        "workspace.assets.list",
        "workspace.assets.add",
        "workspace.assets.prune",
        "workspace.directory.get",
        "workspace.directory.set"
    ];

    public async Task<Result<object?>> InvokeAsync(string method, JsonElement? parameters, CancellationToken cancellationToken)
    {
        switch (method.ToLowerInvariant())
        {
            case "workspace.list":
            {
                var query = new ListWorkspacesQuery(
                    DirectoryFilter: RpcParams.GetString(parameters, "directory"),
                    IncludeAll: RpcParams.GetBool(parameters, "includeAll"));
                return RpcParams.Box(await listWorkspacesHandler.HandleAsync(query, cancellationToken));
            }

            case "workspace.discoverwebapps":
            {
                var dir = RpcParams.GetString(parameters, "directory");
                return RpcParams.Box(await listWorkspacesHandler.DiscoverWebAppsAsync(dir, cancellationToken));
            }

            case "workspace.get":
            {
                var address = RpcParams.GetString(parameters, "address");
                if (string.IsNullOrWhiteSpace(address)) return RpcParams.MissingParam("address");

                var rawView = RpcParams.GetString(parameters, "view") ?? "outline";
                var view = rawView.Trim().ToLowerInvariant() switch
                {
                    "full" => InspectViewMode.Full,
                    "ids" => InspectViewMode.Ids,
                    "spec" => InspectViewMode.Spec,
                    "markdown" or "md" => InspectViewMode.Markdown,
                    _ => InspectViewMode.Outline
                };

                var query = new InspectEntityQuery(address, view, RpcParams.GetString(parameters, "outputDirectory"));
                return RpcParams.Box(await inspectEntityHandler.HandleAsync(query, cancellationToken));
            }

            case "workspace.apply":
            {
                var command = new ApplySpecCommand(
                    TargetAddress: RpcParams.GetString(parameters, "targetAddress"),
                    JsonFilePath: RpcParams.GetString(parameters, "filePath"),
                    InlineJson: RpcParams.GetRawJsonOrString(parameters, "spec") ?? RpcParams.GetRawJsonOrString(parameters, "inlineJson"),
                    WorkingDirectory: RpcParams.GetString(parameters, "workingDirectory"),
                    DryRun: RpcParams.GetBool(parameters, "dryRun"),
                    BuildOutDir: RpcParams.GetString(parameters, "buildOutDir"),
                    ExportSpec: RpcParams.GetString(parameters, "exportSpec"),
                    Quiet: RpcParams.GetBool(parameters, "quiet"),
                    Verbose: RpcParams.GetBool(parameters, "verbose"),
                    VerifyWeb: RpcParams.GetBool(parameters, "verifyWeb"),
                    StaticVerifyOnly: RpcParams.GetBool(parameters, "staticVerifyOnly"),
                    AssetBaseDirectoryOverride: RpcParams.GetString(parameters, "assetBaseDirectory"),
                    InsertAtIndex: RpcParams.GetNullableInt(parameters, "insertAtIndex"),
                    IncludeAllThemes: RpcParams.GetBool(parameters, "includeAllThemes"),
                    EmitSignal: RpcParams.GetBool(parameters, "emitSignal"));
                return RpcParams.Box(await applySpecHandler.HandleAsync(command, cancellationToken));
            }

            case "workspace.patch":
            {
                var address = RpcParams.GetString(parameters, "address");
                if (string.IsNullOrWhiteSpace(address)) return RpcParams.MissingParam("address");

                var command = new PatchEntityCommand(
                    Address: address,
                    JsonFilePath: RpcParams.GetString(parameters, "filePath"),
                    InlineJson: RpcParams.GetRawJsonOrString(parameters, "patch") ?? RpcParams.GetRawJsonOrString(parameters, "inlineJson"),
                    SetPairs: RpcParams.GetStringList(parameters, "set"),
                    MoveSpec: RpcParams.GetString(parameters, "move"),
                    AssetBaseDirectoryOverride: RpcParams.GetString(parameters, "assetBaseDirectory"),
                    MoveToTargetAddress: RpcParams.GetString(parameters, "moveTo"),
                    MoveToIndex: RpcParams.GetNullableInt(parameters, "moveToIndex"),
                    ExactOrderIds: RpcParams.GetStringList(parameters, "exactOrder"),
                    IsMarkdown: RpcParams.GetBool(parameters, "isMarkdown"),
                    MarkdownSubtype: RpcParams.GetString(parameters, "markdownSubtype"),
                    AttachedImagePath: RpcParams.GetString(parameters, "attachedImagePath"));
                return RpcParams.Box(await patchEntityHandler.HandleAsync(command, cancellationToken));
            }

            case "workspace.delete":
            {
                var address = RpcParams.GetString(parameters, "address");
                if (string.IsNullOrWhiteSpace(address)) return RpcParams.MissingParam("address");
                return RpcParams.Box(await deleteEntityHandler.HandleAsync(new DeleteEntityCommand(address), cancellationToken));
            }

            case "workspace.check":
            {
                var address = RpcParams.GetString(parameters, "address");
                if (string.IsNullOrWhiteSpace(address)) return RpcParams.MissingParam("address");
                var command = new LintCommand(address, RpcParams.GetBool(parameters, "quiet"), RpcParams.GetBool(parameters, "verbose"));
                return RpcParams.Box(await lintHandler.HandleAsync(command, cancellationToken));
            }

            case "workspace.assets.list":
            {
                var address = RpcParams.GetString(parameters, "address");
                if (string.IsNullOrWhiteSpace(address)) return RpcParams.MissingParam("address");
                return RpcParams.Box(await listAssetsHandler.HandleAsync(new ListAssetsQuery(address), cancellationToken));
            }

            case "workspace.assets.add":
            {
                var sourceFile = RpcParams.GetString(parameters, "sourceFilePath");
                if (string.IsNullOrWhiteSpace(sourceFile)) return RpcParams.MissingParam("sourceFilePath");
                var command = new AddAssetCommand(
                    WorkspaceAddress: RpcParams.GetString(parameters, "address"),
                    SourceFilePath: sourceFile,
                    TargetDirectory: RpcParams.GetString(parameters, "targetDirectory"),
                    Kind: RpcParams.GetString(parameters, "kind") ?? "auto");
                return RpcParams.Box(await addAssetHandler.HandleAsync(command, cancellationToken));
            }

            case "workspace.assets.prune":
            {
                var address = RpcParams.GetString(parameters, "address");
                if (string.IsNullOrWhiteSpace(address)) return RpcParams.MissingParam("address");
                var command = new PruneAssetsCommand(address, RpcParams.GetBool(parameters, "dryRun"));
                return RpcParams.Box(await pruneAssetsHandler.HandleAsync(command, cancellationToken));
            }

            case "workspace.directory.get":
                return Result<object?>.Success(new { directory = activeWorkspaceDirectory.ActiveDirectory });

            case "workspace.directory.set":
            {
                var dir = RpcParams.GetString(parameters, "directory");
                if (string.IsNullOrWhiteSpace(dir)) return RpcParams.MissingParam("directory");
                var setRes = activeWorkspaceDirectory.SetActiveDirectory(dir);
                return setRes.IsSuccess
                    ? Result<object?>.Success(new { directory = setRes.Value })
                    : Result<object?>.Failure(setRes.Error!);
            }

            default:
                return new Error("Rpc.MethodNotFound", $"Unsupported workspace method '{method}'.", ErrorType.NotFound);
        }
    }
}
