using System.Text.Json;
using Meloberry.Application.Abstractions;
using Meloberry.Application.UseCases.Common;
using Meloberry.Application.UseCases.Diagnostics;
using Meloberry.Application.UseCases.Drafts;
using Meloberry.Application.UseCases.Quizzes;
using Meloberry.Domain.Common;

namespace Meloberry.Gui.Bridge.Controllers;

public sealed class WorkspaceRpcController(
    ListWorkspacesHandler listWorkspacesHandler,
    DiscoverWorkspacePdfsHandler discoverWorkspacePdfsHandler,
    AddAssetHandler addAssetHandler,
    GetSchemaHandler getSchemaHandler,
    GetPrimeGuideHandler getPrimeGuideHandler,
    GetToolchainStatusHandler toolchainStatusHandler,
    ReadWorkspaceAgentsContractHandler readAgentsContractHandler,
    IMutableWorkingDirectoryProvider activeWorkspaceDirectory,
    IWorkspaceSignalWatcher? signalWatcher = null) : IRpcController
{
    public static readonly IReadOnlyList<string> SupportedMethods =
    [
        "workspace.list",
        "workspace.discoverWebApps",
        "workspace.discoverPdfs",
        "workspace.assets.add",
        "spec.get",
        "prime.generate",
        "workspace.agents.read",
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

            case "workspace.discoverpdfs":
            {
                var dir = RpcParams.GetString(parameters, "directory")
                    ?? activeWorkspaceDirectory.ActiveDirectory;
                return RpcParams.Box(await discoverWorkspacePdfsHandler.HandleAsync(
                    new DiscoverWorkspacePdfsQuery(dir),
                    cancellationToken));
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

            case "spec.get":
            {
                var topics = RpcParams.GetStringList(parameters, "topics");
                if (topics is null && RpcParams.GetString(parameters, "topic") is { } singleTopic && !string.IsNullOrWhiteSpace(singleTopic))
                    topics = [singleTopic];

                var query = new GetSchemaQuery(
                    Topics: topics,
                    IncludeIcons: RpcParams.GetBool(parameters, "includeIcons"),
                    IncludeNested: RpcParams.GetBool(parameters, "includeNested"),
                    IncludeTemplates: RpcParams.GetBool(parameters, "includeTemplates"));
                return RpcParams.Box(await getSchemaHandler.HandleAsync(query, cancellationToken));
            }

            case "prime.generate":
            {
                var tcRes = await toolchainStatusHandler.HandleAsync(cancellationToken);
                bool melomgInstalled = tcRes.IsSuccess && tcRes.Value.MelomgInstalled;
                bool melomgRuntimeReady = tcRes.IsSuccess && tcRes.Value.MelomgRuntimeReady;
                var query = new GetPrimeGuideQuery(
                    Topics: RpcParams.GetStringList(parameters, "topics"),
                    Container: RpcParams.GetString(parameters, "container"),
                    Format: RpcParams.GetString(parameters, "format") ?? "card",
                    CliPrefix: RpcParams.GetString(parameters, "cliPrefix") ?? "mby",
                    AuthoringFormat: RpcParams.GetString(parameters, "authoringFormat") ?? "markdownDirectory",
                    WorkspacePath: RpcParams.GetString(parameters, "workspacePath"),
                    OutputFilePath: RpcParams.GetString(parameters, "outputFilePath"),
                    BlueprintFilePath: RpcParams.GetString(parameters, "blueprintFilePath"),
                    InlineBlueprintJson: RpcParams.GetRawJsonOrString(parameters, "blueprint"),
                    Mode: RpcParams.GetString(parameters, "mode"),
                    WrapperShim: RpcParams.GetBool(parameters, "wrapperShim"),
                    PlainText: RpcParams.GetBool(parameters, "plainText"),
                    IncludeMelomgGuidance: melomgInstalled,
                    MelomgRuntimeReady: melomgRuntimeReady);
                return RpcParams.Box(await getPrimeGuideHandler.HandleAsync(query, cancellationToken));
            }

            case "workspace.agents.read":
            {
                var wsDir = RpcParams.GetString(parameters, "workspacePath")
                    ?? activeWorkspaceDirectory.ActiveDirectory;
                var container = RpcParams.GetString(parameters, "container") ?? "session";
                var cliPrefix = RpcParams.GetString(parameters, "cliPrefix") ?? "mby";

                var res = await readAgentsContractHandler.HandleAsync(
                    new ReadWorkspaceAgentsContractQuery(wsDir, container, cliPrefix),
                    cancellationToken);
                if (!res.IsSuccess) return res.Error!;

                return Result<object?>.Success(new
                {
                    exists = res.Value.Exists,
                    path = res.Value.Path,
                    content = res.Value.Content
                });
            }

            case "workspace.directory.set":
            {
                var dir = RpcParams.GetString(parameters, "directory");
                if (string.IsNullOrWhiteSpace(dir)) return RpcParams.MissingParam("directory");
                var setRes = activeWorkspaceDirectory.SetActiveDirectory(dir);
                if (!setRes.IsSuccess)
                    return Result<object?>.Failure(setRes.Error!);

                if (RpcParams.GetBool(parameters, "watch", defaultValue: true) && signalWatcher is not null)
                    signalWatcher.Watch(setRes.Value);

                var watched = signalWatcher?.WatchedDirectory;
                return Result<object?>.Success(new
                {
                    directory = setRes.Value,
                    watchedDirectory = watched,
                    liveSyncActive = !string.IsNullOrWhiteSpace(watched)
                });
            }

            default:
                return new Error("Rpc.MethodNotFound", $"Unsupported workspace method '{method}'.", ErrorType.NotFound);
        }
    }
}
