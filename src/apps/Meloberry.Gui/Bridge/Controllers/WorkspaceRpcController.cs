using System.Text.Json;
using Meloberry.Application.AgentBridge;
using Meloberry.Application.Analytics;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Kernel;
using Meloberry.Application.LiveSync;
using Meloberry.Application.Media;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.Kernel;

namespace Meloberry.Gui.Bridge.Controllers;

public sealed class WorkspaceRpcController(
    ListWorkspacesHandler listWorkspacesHandler,
    DiscoverWebAppsHandler discoverWebAppsHandler,
    DiscoverWorkspacePdfsHandler discoverWorkspacePdfsHandler,
    AddAssetHandler addAssetHandler,
    GetSchemaHandler getSchemaHandler,
    ExportWorkspaceDocsHandler exportWorkspaceDocsHandler,
    BuildAgentPromptHandler buildAgentPromptHandler,
    GetToolchainStatusHandler toolchainStatusHandler,
    ReadWorkspaceAgentsContractHandler readAgentsContractHandler,
    IMutableWorkingDirectoryProvider activeWorkspaceDirectory,
    IWorkspaceSignalWatcher signalWatcher) : IRpcController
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
                return RpcParams.Box(await discoverWebAppsHandler.DiscoverWebAppsAsync(dir, cancellationToken));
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
                var subtype = RpcParams.GetString(parameters, "subtype");

                var query = new GetSchemaQuery(
                    Topics: topics,
                    IncludeIcons: RpcParams.GetBool(parameters, "includeIcons"),
                    IncludeNested: RpcParams.GetBool(parameters, "includeNested"),
                    IncludeTemplates: RpcParams.GetBool(parameters, "includeTemplates") || !string.IsNullOrWhiteSpace(subtype),
                    IncludeJsonSchema: RpcParams.GetBool(parameters, "includeJsonSchema"),
                    Subtype: subtype);
                return RpcParams.Box(await getSchemaHandler.HandleAsync(query, cancellationToken));
            }

            case "prime.generate":
            {
                var (melomgInstalled, melomgRuntimeReady) = await GuiControllerHelpers.GetMelomgFlagsAsync(toolchainStatusHandler, cancellationToken);
                var format = (RpcParams.GetString(parameters, "format") ?? "docs").Trim().ToLowerInvariant();
                if (format is "" or "docs")
                {
                    var res = await exportWorkspaceDocsHandler.HandleAsync(
                        new ExportWorkspaceDocsCommand(
                            WorkspacePath: RpcParams.GetString(parameters, "workspacePath"),
                            OutputFilePath: RpcParams.GetString(parameters, "outputFilePath"),
                            IncludeMelomgGuidance: melomgInstalled,
                            MelomgRuntimeReady: melomgRuntimeReady),
                        cancellationToken);
                    if (!res.IsSuccess) return res.Error!;
                    var r = res.Value;
                    return Result<object?>.Success(new
                    {
                        version = r.Version,
                        guide = r.Message,
                        specTopics = r.SpecTopics,
                        approximateTokens = r.ApproximateTokens,
                        characterCount = r.CharacterCount,
                        writtenPath = r.WrittenPath,
                        exportedFiles = r.ExportedFiles
                    });
                }

                if (format is "prompt")
                {
                    var res = await buildAgentPromptHandler.HandleAsync(
                        new BuildAgentPromptQuery(
                            WorkspacePath: RpcParams.GetString(parameters, "workspacePath"),
                            OutputFilePath: RpcParams.GetString(parameters, "outputFilePath"),
                            BlueprintFilePath: RpcParams.GetString(parameters, "blueprintFilePath"),
                            InlineBlueprintJson: RpcParams.GetRawJsonOrString(parameters, "blueprint"),
                            Mode: RpcParams.GetString(parameters, "mode"),
                            PlainText: RpcParams.GetBool(parameters, "plainText"),
                            IncludeMelomgGuidance: melomgInstalled,
                            MelomgRuntimeReady: melomgRuntimeReady,
                            EducatorRole: RpcParams.GetString(parameters, "educatorRole")),
                        cancellationToken);
                    if (!res.IsSuccess) return res.Error!;
                    var r = res.Value;
                    return Result<object?>.Success(new
                    {
                        version = r.Version,
                        guide = r.Markdown,
                        specTopics = r.SpecTopics,
                        approximateTokens = r.ApproximateTokens,
                        characterCount = r.CharacterCount,
                        writtenPath = r.WrittenPath,
                        plainText = r.PlainText,
                        readiness = r.Readiness
                    });
                }

                return new Error("Prime.InvalidFormat", $"Invalid format '{format}'. Use 'docs' or 'prompt'.", ErrorType.Validation);
            }

            case "workspace.agents.read":
            {
                var wsDir = RpcParams.GetString(parameters, "workspacePath")
                    ?? activeWorkspaceDirectory.ActiveDirectory;

                var res = await readAgentsContractHandler.HandleAsync(
                    new ReadWorkspaceAgentsContractQuery(wsDir),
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
                var activeRes = GuiControllerHelpers.ActivateWorkspaceWatch(
                    activeWorkspaceDirectory,
                    RpcParams.GetBool(parameters, "watch", defaultValue: true) ? signalWatcher : null,
                    dir);
                if (!activeRes.IsSuccess)
                    return Result<object?>.Failure(activeRes.Error!);

                var watched = signalWatcher.WatchedDirectory;
                return Result<object?>.Success(new
                {
                    directory = activeRes.Value,
                    watchedDirectory = watched,
                    liveSyncActive = !string.IsNullOrWhiteSpace(watched)
                });
            }

            default:
                return new Error("Rpc.MethodNotFound", $"Unsupported workspace method '{method}'.", ErrorType.NotFound);
        }
    }
}
