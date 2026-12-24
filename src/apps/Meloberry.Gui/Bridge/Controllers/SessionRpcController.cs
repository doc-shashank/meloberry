using System.Text.Json;
using Meloberry.Application.AgentBridge;
using Meloberry.Application.Drafting;
using Meloberry.Application.Kernel;
using Meloberry.Application.LiveSync;
using Meloberry.Application.Media;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.Kernel;

namespace Meloberry.Gui.Bridge.Controllers;

public sealed class SessionRpcController(
    IWorkspaceRepository workspaceRepository,
    IDraftRepository draftRepository,
    IUploadVaultStore uploadVaultStore,
    CreateManagedSessionHandler createManagedSessionHandler,
    CheckoutAgentWorkbenchHandler checkoutAgentWorkbenchHandler,
    PullSessionMetadataHandler pullSessionMetadataHandler,
    UploadSessionAssetHandler uploadSessionAssetHandler,
    CleanupUploadVaultHandler cleanupUploadVaultHandler,
    GetToolchainStatusHandler toolchainStatusHandler,
    IMutableWorkingDirectoryProvider activeWorkspaceDirectory,
    IWorkspaceSignalWatcher signalWatcher) : IRpcController
{
    public static readonly IReadOnlyList<string> SupportedMethods =
    [
        "session.list",
        "session.create",
        "session.open",
        "session.rename",
        "session.delete",
        "session.upload",
        "session.uploads.list",
        "session.workbench.checkout",
        "session.pull",
        "session.vault.cleanup"
    ];

    public async Task<Result<object?>> InvokeAsync(string method, JsonElement? parameters, CancellationToken cancellationToken)
    {
        switch (method.ToLowerInvariant())
        {
            case "session.list":
            {
                bool includeAll = RpcParams.GetBool(parameters, "includeAll", defaultValue: true);
                int limit = RpcParams.GetNullableInt(parameters, "limit") ?? 50;
                IReadOnlyList<WorkspaceListItem> items = includeAll
                    ? await workspaceRepository.ListWorkspacesAsync(directoryFilter: null, includeAll: true, cancellationToken)
                    : await workspaceRepository.ListRecentSessionsAsync(Math.Clamp(limit, 1, 500), cancellationToken);
                return Result<object?>.Success(new { count = items.Count, sessions = items });
            }

            case "session.create":
            {
                var cmd = new CreateManagedSessionCommand(
                    Title: RpcParams.GetString(parameters, "title"),
                    Description: RpcParams.GetString(parameters, "description"),
                    PresetId: RpcParams.GetString(parameters, "presetId"),
                    EnsureDefaultComponent: RpcParams.GetBool(parameters, "ensureDefaultComponent", defaultValue: false),
                    GuiProcessId: Environment.ProcessId);

                var res = await createManagedSessionHandler.HandleAsync(cmd, cancellationToken);
                if (!res.IsSuccess) return res.Error!;

                GuiControllerHelpers.ActivateWorkspaceWatch(activeWorkspaceDirectory, signalWatcher, res.Value.StorageDirectory);
                return Result<object?>.Success(new
                {
                    sessionId = res.Value.SessionId,
                    storageDirectory = res.Value.StorageDirectory,
                    draft = res.Value.Draft,
                    session = res.Value.CatalogEntry,
                    liveSyncActive = !string.IsNullOrWhiteSpace(signalWatcher.WatchedDirectory),
                    watchedDirectory = signalWatcher.WatchedDirectory
                });
            }

            case "session.open":
            {
                var sessionId = RpcParams.GetString(parameters, "sessionId");
                if (string.IsNullOrWhiteSpace(sessionId)) return RpcParams.MissingParam("sessionId");

                var entry = await workspaceRepository.GetCatalogEntryAsync(sessionId.Trim(), cancellationToken);
                if (entry is null)
                    return SessionErrors.NotFound(sessionId.Trim());

                if (string.Equals(entry.Status, "Damaged", StringComparison.OrdinalIgnoreCase))
                {
                    return new Error(
                        "Session.MetadataDamaged",
                        entry.LastError ?? $"Session '{entry.Id}' metadata is damaged and cannot be opened.",
                        ErrorType.Failure,
                        Hint: "You can safely delete the damaged session via 'session.delete'.");
                }

                if (string.Equals(entry.Status, "Published", StringComparison.OrdinalIgnoreCase))
                {
                    var diagRes = await workspaceRepository.FindSessionWithDiagnosticsAsync(entry.Id, cancellationToken);
                    if (!diagRes.IsSuccess)
                        return diagRes.Error!;
                }

                if (!Directory.Exists(entry.StorageDirectory))
                {
                    var missingMsg = $"Session '{entry.Id}' storage folder is missing at '{entry.StorageDirectory}'.";
                    await workspaceRepository.MarkSessionDamagedAsync(entry.Id, missingMsg, cancellationToken);
                    return new Error("Session.MetadataDamaged", missingMsg, ErrorType.Failure);
                }

                var draftRes = await draftRepository.LoadOrCreateDefaultAsync(entry.StorageDirectory, cancellationToken);
                if (!draftRes.IsSuccess)
                {
                    await workspaceRepository.MarkSessionDamagedAsync(entry.Id, draftRes.Error!.Description, cancellationToken);
                    return new Error("Session.MetadataDamaged", $"Session '{entry.Id}' draft is damaged: {draftRes.Error!.Description}", ErrorType.Failure);
                }

                await workspaceRepository.SetGuiActiveSessionHintAsync(entry.Id, Environment.ProcessId, cancellationToken);
                GuiControllerHelpers.ActivateWorkspaceWatch(activeWorkspaceDirectory, signalWatcher, entry.StorageDirectory);

                var uploads = await uploadVaultStore.ListSessionUploadsAsync(entry.Id, cancellationToken);
                var refreshedEntry = await workspaceRepository.GetCatalogEntryAsync(entry.Id, cancellationToken) ?? entry;

                return Result<object?>.Success(new
                {
                    session = refreshedEntry,
                    draft = draftRes.Value.ToSnapshot() with { WorkingDirectory = entry.StorageDirectory },
                    uploads,
                    liveSyncActive = !string.IsNullOrWhiteSpace(signalWatcher.WatchedDirectory),
                    watchedDirectory = signalWatcher.WatchedDirectory
                });
            }

            case "session.rename":
            {
                var sessionId = RpcParams.GetString(parameters, "sessionId");
                var title = RpcParams.GetString(parameters, "title");
                if (string.IsNullOrWhiteSpace(sessionId)) return RpcParams.MissingParam("sessionId");
                if (string.IsNullOrWhiteSpace(title)) return RpcParams.MissingParam("title");

                bool hasDesc = RpcParams.TryGetProperty(parameters, "description", out _);
                var desc = RpcParams.GetString(parameters, "description");
                var renameRes = await workspaceRepository.RenameSessionAsync(sessionId.Trim(), title, hasDesc ? desc : null, cancellationToken);
                if (!renameRes.IsSuccess) return renameRes.Error!;

                if (Directory.Exists(renameRes.Value.StorageDirectory))
                {
                    var draftRes = await draftRepository.LoadOrCreateDefaultAsync(renameRes.Value.StorageDirectory, cancellationToken);
                    if (draftRes.IsSuccess)
                    {
                        var patchRes = draftRes.Value.PatchMetadata(
                            title: title.Trim(),
                            hasTitle: true,
                            description: hasDesc ? desc : null,
                            hasDescription: hasDesc,
                            workflowMode: null,
                            useMelomgForPdfs: null,
                            allowPlaceholdersOnFinalize: null,
                            sourceText: null,
                            hasSourceText: false);
                        if (patchRes.IsSuccess)
                            await draftRepository.SaveAsync(renameRes.Value.StorageDirectory, draftRes.Value, cancellationToken);
                    }
                }

                return Result<object?>.Success(renameRes.Value);
            }

            case "session.delete":
            {
                var sessionId = RpcParams.GetString(parameters, "sessionId");
                if (string.IsNullOrWhiteSpace(sessionId)) return RpcParams.MissingParam("sessionId");

                var trimmedId = sessionId.Trim();
                var entry = await workspaceRepository.GetCatalogEntryAsync(trimmedId, cancellationToken);
                if (entry is null)
                    return SessionErrors.NotFound(trimmedId);

                await workspaceRepository.DeleteSessionAsync(trimmedId, cancellationToken);
                return Result<object?>.Success(new { deleted = true, sessionId = trimmedId });
            }

            case "session.upload":
            {
                var sourceFilePath = RpcParams.GetString(parameters, "sourceFilePath");
                if (string.IsNullOrWhiteSpace(sourceFilePath)) return RpcParams.MissingParam("sourceFilePath");

                var res = await uploadSessionAssetHandler.HandleAsync(
                    new UploadSessionAssetCommand(
                        SessionId: RpcParams.GetString(parameters, "sessionId"),
                        SourceFilePath: sourceFilePath,
                        Role: RpcParams.GetString(parameters, "role") ?? "source"),
                    cancellationToken);
                return RpcParams.Box(res);
            }

            case "session.uploads.list":
            {
                var sessionId = RpcParams.GetString(parameters, "sessionId");
                if (string.IsNullOrWhiteSpace(sessionId)) return RpcParams.MissingParam("sessionId");

                var uploads = await uploadVaultStore.ListSessionUploadsAsync(sessionId.Trim(), cancellationToken);
                return Result<object?>.Success(new { sessionId = sessionId.Trim(), count = uploads.Count, uploads });
            }

            case "session.workbench.checkout":
            {
                var targetDirectory = RpcParams.GetString(parameters, "targetDirectory");
                if (string.IsNullOrWhiteSpace(targetDirectory)) return RpcParams.MissingParam("targetDirectory");

                var (melomgInstalled, melomgRuntimeReady) = await GuiControllerHelpers.GetMelomgFlagsAsync(toolchainStatusHandler, cancellationToken);
                var res = await checkoutAgentWorkbenchHandler.HandleAsync(
                    new CheckoutAgentWorkbenchCommand(
                        SessionId: RpcParams.GetString(parameters, "sessionId"),
                        TargetDirectory: targetDirectory,
                        CopyUploads: RpcParams.GetBool(parameters, "copyUploads", defaultValue: true),
                        CopyDraftSnapshot: RpcParams.GetBool(parameters, "copyDraftSnapshot", defaultValue: true),
                        IncludeMelomgGuidance: melomgInstalled,
                        MelomgRuntimeReady: melomgRuntimeReady),
                    cancellationToken);
                return RpcParams.Box(res);
            }

            case "session.pull":
            {
                var outputDirectory = RpcParams.GetString(parameters, "outputDirectory");
                if (string.IsNullOrWhiteSpace(outputDirectory)) return RpcParams.MissingParam("outputDirectory");

                var res = await pullSessionMetadataHandler.HandleAsync(
                    new PullSessionMetadataCommand(
                        SessionId: RpcParams.GetString(parameters, "sessionId"),
                        OutputDirectory: outputDirectory,
                        IncludeUploads: RpcParams.GetBool(parameters, "includeUploads", defaultValue: false)),
                    cancellationToken);
                return RpcParams.Box(res);
            }

            case "session.vault.cleanup":
            {
                var res = await cleanupUploadVaultHandler.HandleAsync(cancellationToken);
                return Result<object?>.Success(res);
            }

            default:
                return new Error("Rpc.MethodNotFound", $"Unsupported session method '{method}'.", ErrorType.NotFound);
        }
    }
}
