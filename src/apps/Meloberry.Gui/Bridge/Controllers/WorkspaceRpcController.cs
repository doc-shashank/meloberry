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
    AddAssetHandler addAssetHandler,
    GetSchemaHandler getSchemaHandler,
    GetPrimeGuideHandler getPrimeGuideHandler,
    IMutableWorkingDirectoryProvider activeWorkspaceDirectory,
    IWorkspaceSignalWatcher? signalWatcher = null,
    IPdfFigureExtractionPort? pdfExtraction = null) : IRpcController
{
    public static readonly IReadOnlyList<string> SupportedMethods =
    [
        "workspace.list",
        "workspace.discoverWebApps",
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
                var (melomgInstalled, melomgRuntimeReady) = await ProbeMelomgAsync(cancellationToken);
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
                if (!string.IsNullOrWhiteSpace(wsDir))
                {
                    try
                    {
                        var fullWs = Path.GetFullPath(wsDir.Trim());
                        var agentsPath = Path.Combine(fullWs, "AGENTS.md");
                        if (File.Exists(agentsPath))
                        {
                            var content = await File.ReadAllTextAsync(agentsPath, cancellationToken);
                            return Result<object?>.Success(new
                            {
                                exists = true,
                                path = agentsPath,
                                content
                            });
                        }
                    }
                    catch
                    {
                        // Fall back to regenerated preview below.
                    }
                }

                var container = RpcParams.GetString(parameters, "container") ?? "session";
                var containerWire = container.Trim().ToLowerInvariant() switch
                {
                    "standalonearticle" or "standalone-article" or "standalone_article" or "article" => "article",
                    "standalonequiz" or "standalone-quiz" or "standalone_quiz" or "quiz" => "quiz",
                    _ => "session"
                };
                var cliPrefix = RpcParams.GetString(parameters, "cliPrefix") ?? "mby";
                var (melomgInstalled, melomgRuntimeReady) = await ProbeMelomgAsync(cancellationToken);
                var fallback = await getPrimeGuideHandler.HandleAsync(
                    new GetPrimeGuideQuery(
                        Container: containerWire,
                        Format: "agents-md",
                        CliPrefix: cliPrefix,
                        WorkspacePath: wsDir,
                        WrapperShim: false,
                        ExtraSections: [ActivateWorkspaceHandler.BuildLiveCliWorkflowSection(cliPrefix, containerWire, melomgInstalled, melomgRuntimeReady)],
                        IncludeMelomgGuidance: melomgInstalled,
                        MelomgRuntimeReady: melomgRuntimeReady),
                    cancellationToken);
                if (!fallback.IsSuccess) return fallback.Error!;

                return Result<object?>.Success(new
                {
                    exists = false,
                    path = string.IsNullOrWhiteSpace(wsDir) ? null : Path.Combine(wsDir, "AGENTS.md"),
                    content = fallback.Value.Guide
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

    private async Task<(bool MelomgInstalled, bool MelomgRuntimeReady)> ProbeMelomgAsync(CancellationToken cancellationToken)
    {
        if (pdfExtraction is null)
            return (false, false);

        var statusRes = await pdfExtraction.GetRuntimeStatusAsync(cancellationToken);
        if (!statusRes.IsSuccess)
            return (false, false);

        var st = statusRes.Value;
        bool installed = pdfExtraction.IsAvailable &&
            !string.Equals(st.ActiveInferenceEngine, "melomg-cli-missing", StringComparison.OrdinalIgnoreCase);
        bool ready = installed && st.IsInstalled && st.PretrainedModelInstalled;
        return (installed, ready);
    }
}
