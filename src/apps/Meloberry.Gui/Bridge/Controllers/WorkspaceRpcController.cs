using System.Text.Json;
using Meloberry.Application.Abstractions;
using Meloberry.Application.UseCases.Common;
using Meloberry.Application.UseCases.Diagnostics;
using Meloberry.Application.UseCases.Drafts;
using Meloberry.Application.UseCases.Json;
using Meloberry.Application.UseCases.Quizzes;
using Meloberry.Domain.Common;

namespace Meloberry.Gui.Bridge.Controllers;

public sealed class WorkspaceRpcController(
    ListWorkspacesHandler listWorkspacesHandler,
    InspectEntityHandler inspectEntityHandler,
    ApplySpecHandler applySpecHandler,
    PatchEntityHandler patchEntityHandler,
    CloneEntityHandler cloneEntityHandler,
    DeleteEntityHandler deleteEntityHandler,
    LintHandler lintHandler,
    ListAssetsHandler listAssetsHandler,
    AddAssetHandler addAssetHandler,
    PruneAssetsHandler pruneAssetsHandler,
    ScaffoldHandler scaffoldHandler,
    BatchOperationsHandler batchOperationsHandler,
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
        "workspace.get",
        "workspace.apply",
        "workspace.patch",
        "workspace.clone",
        "workspace.delete",
        "workspace.check",
        "workspace.assets.list",
        "workspace.assets.add",
        "workspace.assets.prune",
        "workspace.scaffold",
        "workspace.batch",
        "spec.get",
        "prime.generate",
        "workspace.agents.read",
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

            case "workspace.clone":
            {
                var address = RpcParams.GetString(parameters, "address");
                if (string.IsNullOrWhiteSpace(address)) return RpcParams.MissingParam("address");

                var command = new CloneEntityCommand(
                    Address: address,
                    TargetContainerAddress: RpcParams.GetString(parameters, "targetContainerAddress") ?? RpcParams.GetString(parameters, "to"),
                    InsertAtIndex: RpcParams.GetNullableInt(parameters, "insertAtIndex") ?? RpcParams.GetNullableInt(parameters, "at"),
                    NewRef: RpcParams.GetString(parameters, "newRef") ?? RpcParams.GetString(parameters, "ref"));
                return RpcParams.Box(await cloneEntityHandler.HandleAsync(command, cancellationToken));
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

            case "workspace.scaffold":
            {
                var command = new ScaffoldCommand(
                    InputFilePath: RpcParams.GetString(parameters, "inputFilePath") ?? RpcParams.GetString(parameters, "filePath"),
                    InlineJson: RpcParams.GetRawJsonOrString(parameters, "blueprint") ?? RpcParams.GetRawJsonOrString(parameters, "inlineJson"),
                    Format: RpcParams.GetString(parameters, "format") ?? "md",
                    OutputPath: RpcParams.GetString(parameters, "outputPath"),
                    Apply: RpcParams.GetBool(parameters, "apply"),
                    AllowPlaceholders: RpcParams.GetBool(parameters, "allowPlaceholders"),
                    ApplyWorkingDirectory: RpcParams.GetString(parameters, "applyWorkingDirectory"),
                    BaseDirectoryOverride: RpcParams.GetString(parameters, "baseDirectory"));
                return RpcParams.Box(await scaffoldHandler.HandleAsync(command, cancellationToken));
            }

            case "workspace.batch":
            {
                var command = new BatchOperationsCommand(
                    JsonFilePath: RpcParams.GetString(parameters, "filePath"),
                    InlineJson: RpcParams.GetRawJsonOrString(parameters, "operations") ?? RpcParams.GetRawJsonOrString(parameters, "inlineJson"));
                return RpcParams.Box(await batchOperationsHandler.HandleAsync(command, cancellationToken));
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

            case "workspace.directory.get":
                return Result<object?>.Success(new { directory = activeWorkspaceDirectory.ActiveDirectory });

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
