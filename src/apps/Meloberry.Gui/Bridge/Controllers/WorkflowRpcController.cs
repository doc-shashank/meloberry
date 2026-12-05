using System.Text.Json;
using Meloberry.Application.Abstractions;
using Meloberry.Application.UseCases.Diagnostics;
using Meloberry.Application.UseCases.Drafts;
using Meloberry.Application.UseCases.Packaging;
using Meloberry.Domain.Common;

namespace Meloberry.Gui.Bridge.Controllers;

public sealed class WorkflowRpcController(
    ActivateWorkspaceHandler activateWorkspaceHandler,
    OpenPackageForEditingHandler openPackageForEditingHandler,
    OpenViewerTargetHandler openViewerTargetHandler,
    CloseViewerTargetHandler closeViewerTargetHandler,
    GetToolchainStatusHandler toolchainStatusHandler,
    LocalServerSessionStore serverStore,
    IMutableWorkingDirectoryProvider workingDirectoryProvider,
    IWorkspaceSignalWatcher signalWatcher,
    IWorkspaceAgentBridgeWriter? agentBridgeWriter = null) : IRpcController
{
    public static readonly IReadOnlyList<string> SupportedMethods =
    [
        "workflow.activate",
        "workflow.openPackageForEdit",
        "viewer.open",
        "viewer.close"
    ];

    public async Task<Result<object?>> InvokeAsync(string method, JsonElement? parameters, CancellationToken cancellationToken)
    {
        switch (method.ToLowerInvariant())
        {
            case "workflow.activate":
            {
                var containerRes = DraftEnumParser.ParseOptionalContainer(RpcParams.GetString(parameters, "container"));
                if (!containerRes.IsSuccess) return containerRes.Error!;

                bool agenticMode = RpcParams.GetBool(parameters, "agenticMode", defaultValue: true);
                if (RpcParams.TryGetProperty(parameters, "writeAgentsMd", out _) &&
                    !RpcParams.GetBool(parameters, "writeAgentsMd", defaultValue: true))
                {
                    agenticMode = false;
                }

                if (agenticMode && string.IsNullOrWhiteSpace(agentBridgeWriter?.ResolveCliExecutablePath()))
                {
                    return new Error(
                        "Toolchain.CliRequired",
                        "Meloberry CLI (mby) is required for the Agentic Pipeline. Install mby or switch to Manual Studio.",
                        ErrorType.Validation);
                }

                var tcRes = await toolchainStatusHandler.HandleAsync(cancellationToken);
                bool melomgInstalled = tcRes.IsSuccess && tcRes.Value.MelomgInstalled;
                bool melomgRuntimeReady = tcRes.IsSuccess && tcRes.Value.MelomgRuntimeReady;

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
                    WriteAgentsMd: agenticMode,
                    IncludeMelomgGuidance: melomgInstalled,
                    MelomgRuntimeReady: melomgRuntimeReady);

                var res = await activateWorkspaceHandler.HandleAsync(command, cancellationToken);
                if (!res.IsSuccess) return res.Error!;

                var setDirRes = workingDirectoryProvider.SetActiveDirectory(res.Value.WorkspacePath);
                if (setDirRes.IsSuccess)
                    signalWatcher.Watch(setDirRes.Value);

                return Result<object?>.Success(new
                {
                    workspacePath = res.Value.WorkspacePath,
                    draft = res.Value.Draft,
                    agentsMdPath = res.Value.AgentsMdPath,
                    cliResolved = res.Value.CliResolved,
                    cliPath = res.Value.CliPath,
                    liveSyncActive = !string.IsNullOrWhiteSpace(signalWatcher.WatchedDirectory),
                    watchedDirectory = signalWatcher.WatchedDirectory
                });
            }

            case "workflow.openpackageforedit":
            {
                var packagePath = RpcParams.GetString(parameters, "packagePath");
                if (string.IsNullOrWhiteSpace(packagePath)) return RpcParams.MissingParam("packagePath");

                bool activateBridge = RpcParams.GetBool(parameters, "activateAgentBridge");
                if (activateBridge && string.IsNullOrWhiteSpace(agentBridgeWriter?.ResolveCliExecutablePath()))
                {
                    return new Error(
                        "Toolchain.CliRequired",
                        "Meloberry CLI (mby) is required to export AGENTS.md. Install mby or uncheck AGENTS.md export.",
                        ErrorType.Validation);
                }

                var tcRes = await toolchainStatusHandler.HandleAsync(cancellationToken);
                bool melomgInstalled = tcRes.IsSuccess && tcRes.Value.MelomgInstalled;
                bool melomgRuntimeReady = tcRes.IsSuccess && tcRes.Value.MelomgRuntimeReady;

                var command = new OpenPackageForEditingCommand(
                    PackagePath: packagePath,
                    WorkingDirectory: RpcParams.GetString(parameters, "workingDirectory"),
                    ActivateAgentBridge: activateBridge,
                    IncludeMelomgGuidance: melomgInstalled,
                    MelomgRuntimeReady: melomgRuntimeReady);

                var res = await openPackageForEditingHandler.HandleAsync(command, cancellationToken);
                if (!res.IsSuccess) return res.Error!;

                var setDirRes = workingDirectoryProvider.SetActiveDirectory(res.Value.WorkspacePath);
                if (setDirRes.IsSuccess)
                    signalWatcher.Watch(setDirRes.Value);

                return Result<object?>.Success(new
                {
                    workspacePath = res.Value.WorkspacePath,
                    importedWorkspaceId = res.Value.ImportedWorkspaceId,
                    importedKind = res.Value.ImportedKind,
                    draft = res.Value.Draft,
                    copiedAssetCount = res.Value.CopiedAssetCount,
                    agentsMdPath = res.Value.AgentsMdPath,
                    cliResolved = res.Value.CliResolved,
                    cliPath = res.Value.CliPath,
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

            default:
                return new Error("Rpc.MethodNotFound", $"Unsupported workflow method '{method}'.", ErrorType.NotFound);
        }
    }
}
