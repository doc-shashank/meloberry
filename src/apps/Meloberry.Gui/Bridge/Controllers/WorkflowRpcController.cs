using System.Text.Json;
using Meloberry.Application.Abstractions;
using Meloberry.Application.UseCases.Drafts;
using Meloberry.Application.UseCases.Packaging;
using Meloberry.Domain.Common;
using Meloberry.Gui.Mcp;

namespace Meloberry.Gui.Bridge.Controllers;

public sealed class WorkflowRpcController(
    ActivateWorkspaceHandler activateWorkspaceHandler,
    OpenPackageForEditingHandler openPackageForEditingHandler,
    OpenViewerTargetHandler openViewerTargetHandler,
    CloseViewerTargetHandler closeViewerTargetHandler,
    IViewerSessionManager viewerSessionManager,
    LocalServerSessionStore serverStore,
    IMutableWorkingDirectoryProvider workingDirectoryProvider,
    IWorkspaceSignalWatcher signalWatcher,
    IMcpServerStatusProvider? mcpServer = null) : IRpcController
{
    public static readonly IReadOnlyList<string> SupportedMethods =
    [
        "workflow.activate",
        "workflow.openPackageForEdit",
        "viewer.open",
        "viewer.close",
        "viewer.status"
    ];

    public async Task<Result<object?>> InvokeAsync(string method, JsonElement? parameters, CancellationToken cancellationToken)
    {
        switch (method.ToLowerInvariant())
        {
            case "workflow.activate":
            {
                var containerRes = DraftEnumParser.ParseOptionalContainer(RpcParams.GetString(parameters, "container"));
                if (!containerRes.IsSuccess) return containerRes.Error!;

                var command = new ActivateWorkspaceCommand(
                    WorkspacePath: RpcParams.GetString(parameters, "workspacePath"),
                    Container: containerRes.Value,
                    Title: RpcParams.GetString(parameters, "title"),
                    HasTitle: RpcParams.TryGetProperty(parameters, "title", out _),
                    Description: RpcParams.GetString(parameters, "description"),
                    HasDescription: RpcParams.TryGetProperty(parameters, "description", out _),
                    EnsureDefaultComponent: RpcParams.GetBool(parameters, "ensureDefaultComponent", defaultValue: true),
                    EmitSignal: RpcParams.GetBool(parameters, "emitSignal", defaultValue: true),
                    Source: "gui",
                    McpEndpointUrl: mcpServer?.EndpointUrl);

                var res = await activateWorkspaceHandler.HandleAsync(command, cancellationToken);
                if (!res.IsSuccess) return res.Error!;

                workingDirectoryProvider.SetActiveDirectory(res.Value.WorkspacePath);
                signalWatcher.Watch(res.Value.WorkspacePath);

                return Result<object?>.Success(new
                {
                    workspacePath = res.Value.WorkspacePath,
                    draft = res.Value.Draft,
                    agentsMdPath = res.Value.AgentsMdPath,
                    controlBatPath = res.Value.ControlBatPath,
                    cliResolved = res.Value.CliResolved,
                    cliPath = res.Value.CliPath,
                    mcpEndpointUrl = mcpServer?.EndpointUrl,
                    mcpRunning = mcpServer?.IsRunning ?? false,
                    liveSyncActive = !string.IsNullOrWhiteSpace(signalWatcher.WatchedDirectory),
                    watchedDirectory = signalWatcher.WatchedDirectory
                });
            }

            case "workflow.openpackageforedit":
            {
                var packagePath = RpcParams.GetString(parameters, "packagePath");
                if (string.IsNullOrWhiteSpace(packagePath)) return RpcParams.MissingParam("packagePath");

                var command = new OpenPackageForEditingCommand(
                    PackagePath: packagePath,
                    WorkingDirectory: RpcParams.GetString(parameters, "workingDirectory"),
                    ActivateAgentBridge: RpcParams.GetBool(parameters, "activateAgentBridge"));

                var res = await openPackageForEditingHandler.HandleAsync(command, cancellationToken);
                if (!res.IsSuccess) return res.Error!;

                workingDirectoryProvider.SetActiveDirectory(res.Value.WorkspacePath);
                signalWatcher.Watch(res.Value.WorkspacePath);

                return Result<object?>.Success(new
                {
                    workspacePath = res.Value.WorkspacePath,
                    importedWorkspaceId = res.Value.ImportedWorkspaceId,
                    importedKind = res.Value.ImportedKind,
                    draft = res.Value.Draft,
                    copiedAssetCount = res.Value.CopiedAssetCount,
                    agentsMdPath = res.Value.AgentsMdPath,
                    controlBatPath = res.Value.ControlBatPath,
                    cliResolved = res.Value.CliResolved,
                    cliPath = res.Value.CliPath,
                    mcpEndpointUrl = mcpServer?.EndpointUrl,
                    mcpRunning = mcpServer?.IsRunning ?? false,
                    liveSyncActive = !string.IsNullOrWhiteSpace(signalWatcher.WatchedDirectory),
                    watchedDirectory = signalWatcher.WatchedDirectory
                });
            }

            case "viewer.open":
            {
                var targetPath = RpcParams.GetString(parameters, "targetPath")
                    ?? RpcParams.GetString(parameters, "path");
                if (string.IsNullOrWhiteSpace(targetPath)) return RpcParams.MissingParam("targetPath");

                await serverStore.StopPreviewAsync();

                var res = await openViewerTargetHandler.HandleAsync(
                    new OpenViewerTargetCommand(targetPath),
                    cancellationToken);
                return RpcParams.Box(res);
            }

            case "viewer.close":
            {
                await serverStore.StopPreviewAsync();
                var res = await closeViewerTargetHandler.HandleAsync(cancellationToken);
                return res.IsSuccess
                    ? Result<object?>.Success(new { closed = res.Value })
                    : Result<object?>.Failure(res.Error!);
            }

            case "viewer.status":
            {
                return Result<object?>.Success(new
                {
                    active = viewerSessionManager.ActiveSession is not null,
                    session = viewerSessionManager.ActiveSession
                });
            }

            default:
                return new Error("Rpc.MethodNotFound", $"Unsupported workflow method '{method}'.", ErrorType.NotFound);
        }
    }
}
