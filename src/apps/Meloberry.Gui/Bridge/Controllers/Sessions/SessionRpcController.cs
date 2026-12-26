using System.Text.Json;
using Meloberry.Application.AgentBridge;
using Meloberry.Application.Drafting;
using Meloberry.Application.Kernel;
using Meloberry.Application.Media;
using Meloberry.Application.Orchestration;
using Meloberry.Application.WebApp;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.Drafting.Drafts;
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
    CompileWebAppHandler compileWebAppHandler,
    OpenViewerTargetHandler openViewerTargetHandler,
    ReadWorkspaceAgentsContractHandler readAgentsContractHandler,
    GetToolchainStatusHandler toolchainStatusHandler,
    IStoragePathProvider storagePathProvider,
    IMutableWorkingDirectoryProvider activeWorkspaceDirectory,
    FinalizeDraftHandler? finalizeDraftHandler = null,
    ListTaxonomyHandler? listTaxonomyHandler = null,
    PruneOrphanTaxonomyHandler? pruneOrphanTaxonomyHandler = null) : IRpcController
{
    public static readonly IReadOnlyList<string> SupportedMethods =
    [
        "session.list",
        "session.create",
        "session.open",
        "session.study",
        "session.rename",
        "session.delete",
        "session.upload",
        "session.uploads.list",
        "session.workbench.checkout",
        "session.pull",
        "session.vault.cleanup",
        "taxonomy.list",
        "taxonomy.pruneOrphans"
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
                    GuiProcessId: Environment.ProcessId,
                    Subject: RpcParams.GetString(parameters, "subject"),
                    Topic: RpcParams.GetString(parameters, "topic"));

                var res = await createManagedSessionHandler.HandleAsync(cmd, cancellationToken);
                if (!res.IsSuccess) return res.Error!;

                var uploadedAssets = new List<object>();
                var uploadWarnings = new List<string>();
                var initialUploads = RpcParams.GetStringList(parameters, "initialUploads");
                if (initialUploads is { Count: > 0 })
                {
                    foreach (var filePath in initialUploads)
                    {
                        if (string.IsNullOrWhiteSpace(filePath)) continue;
                        var upRes = await uploadSessionAssetHandler.HandleAsync(
                            new UploadSessionAssetCommand(res.Value.SessionId, filePath.Trim(), Role: "source"),
                            cancellationToken);
                        if (upRes.IsSuccess)
                            uploadedAssets.Add(upRes.Value);
                        else
                            uploadWarnings.Add($"{Path.GetFileName(filePath)}: {upRes.Error!.Description}");
                    }
                }

                activeWorkspaceDirectory.SetActiveDirectory(res.Value.StorageDirectory);
                return Result<object?>.Success(new
                {
                    sessionId = res.Value.SessionId,
                    storageDirectory = res.Value.StorageDirectory,
                    draft = res.Value.Draft,
                    session = res.Value.CatalogEntry,
                    uploads = uploadedAssets,
                    uploadWarnings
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

                if (string.Equals(entry.Status, "Ready", StringComparison.OrdinalIgnoreCase))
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
                activeWorkspaceDirectory.SetActiveDirectory(entry.StorageDirectory);

                var uploads = await uploadVaultStore.ListSessionUploadsAsync(entry.Id, cancellationToken);
                var refreshedEntry = await workspaceRepository.GetCatalogEntryAsync(entry.Id, cancellationToken) ?? entry;
                var agentsRes = await readAgentsContractHandler.HandleAsync(
                    new ReadWorkspaceAgentsContractQuery(entry.StorageDirectory),
                    cancellationToken);

                return Result<object?>.Success(new
                {
                    sessionId = refreshedEntry.Id,
                    session = refreshedEntry,
                    draft = draftRes.Value.ToSnapshot() with { WorkingDirectory = entry.StorageDirectory },
                    uploads,
                    agentsContract = new
                    {
                        exists = agentsRes.IsSuccess && agentsRes.Value.Exists,
                        path = agentsRes.IsSuccess ? agentsRes.Value.Path : string.Empty
                    }
                });
            }

            case "session.study":
            {
                var sessionId = RpcParams.GetString(parameters, "sessionId");
                if (string.IsNullOrWhiteSpace(sessionId)) return RpcParams.MissingParam("sessionId");

                var trimmedId = sessionId.Trim();
                var entry = await workspaceRepository.GetCatalogEntryAsync(trimmedId, cancellationToken);
                if (entry is null)
                    return SessionErrors.NotFound(trimmedId);

                // Auto-Ready: compile valid draft in-place if not yet compiled or if draft is newer than DB
                bool needsAutoCompile = !string.Equals(entry.Status, "Ready", StringComparison.OrdinalIgnoreCase);
                if (!needsAutoCompile && Directory.Exists(entry.StorageDirectory))
                {
                    var draftPath = Path.Combine(entry.StorageDirectory, ".meloberry", "draft.json");
                    var dbPath = Path.Combine(entry.StorageDirectory, $"{entry.Id}.db");
                    if (File.Exists(draftPath) && (!File.Exists(dbPath) || File.GetLastWriteTimeUtc(draftPath) > File.GetLastWriteTimeUtc(dbPath)))
                        needsAutoCompile = true;
                }

                if (needsAutoCompile && finalizeDraftHandler is not null && Directory.Exists(entry.StorageDirectory))
                {
                    var draftRes = await draftRepository.LoadOrCreateDefaultAsync(entry.StorageDirectory, cancellationToken);
                    if (draftRes.IsSuccess && draftRes.Value.EvaluateReadiness().IsReady)
                    {
                        var autoFin = await finalizeDraftHandler.HandleAsync(
                            new FinalizeDraftCommand(
                                WorkspacePath: entry.StorageDirectory,
                                SessionId: entry.Id,
                                AllowPlaceholders: false,
                                ExportTarget: DraftExportTarget.LocalOnly),
                            cancellationToken);
                        if (autoFin.IsSuccess)
                            entry = await workspaceRepository.GetCatalogEntryAsync(trimmedId, cancellationToken) ?? entry;
                    }
                }

                if (!string.Equals(entry.Status, "Ready", StringComparison.OrdinalIgnoreCase))
                {
                    return new Error(
                        "Session.DraftIncomplete",
                        "This session is still an incomplete draft. Complete all required content before viewing it in the Study Reader.",
                        ErrorType.Validation,
                        Hint: "Open the session via Edit and fill any missing blocks or questions.");
                }

                var diagRes = await workspaceRepository.FindSessionWithDiagnosticsAsync(entry.Id, cancellationToken);
                if (!diagRes.IsSuccess || diagRes.Value is null)
                {
                    return diagRes.Error ?? new Error(
                        "Session.NotPublished",
                        "Finalize this session before opening it in the Study Reader.",
                        ErrorType.Validation);
                }

                var previewWebDir = Path.Combine(storagePathProvider.AppDataDirectory, "session_preview_web", entry.Id);
                var buildRes = await compileWebAppHandler.HandleAsync(
                    new CompileWebAppCommand(
                        Address: entry.Id,
                        OutputDirectory: previewWebDir,
                        IncludeAllThemes: true,
                        ThemeOverride: RpcParams.GetString(parameters, "themeOverride")),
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
                    title = entry.Title,
                    sessionId = entry.Id,
                    targetKind = viewer.TargetKind,
                    sourcePath = viewer.SourcePath,
                    servedRootPath = viewer.ServedRootPath,
                    isEphemeral = viewer.IsEphemeral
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
                bool hasSubject = RpcParams.TryGetProperty(parameters, "subject", out _);
                var subject = RpcParams.GetString(parameters, "subject");
                bool hasTopic = RpcParams.TryGetProperty(parameters, "topic", out _);
                var topic = RpcParams.GetString(parameters, "topic");
                var renameRes = await workspaceRepository.RenameSessionAsync(
                    sessionId.Trim(),
                    title,
                    description: hasDesc ? desc : null,
                    subject: hasSubject ? subject : null,
                    topic: hasTopic ? topic : null,
                    cancellationToken: cancellationToken);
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
                            usePdfExtraction: null,
                            allowPlaceholdersOnFinalize: null,
                            sourceText: null,
                            hasSourceText: false,
                            subject: hasSubject ? renameRes.Value.Subject : null,
                            hasSubject: hasSubject,
                            topic: hasTopic ? renameRes.Value.Topic : null,
                            hasTopic: hasTopic);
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

                var pdfRuntimeReady = await GuiControllerHelpers.GetPdfRuntimeReadyAsync(toolchainStatusHandler, cancellationToken);
                var res = await checkoutAgentWorkbenchHandler.HandleAsync(
                    new CheckoutAgentWorkbenchCommand(
                        SessionId: RpcParams.GetString(parameters, "sessionId"),
                        TargetDirectory: targetDirectory,
                        CopyUploads: RpcParams.GetBool(parameters, "copyUploads", defaultValue: true),
                        CopyDraftSnapshot: RpcParams.GetBool(parameters, "copyDraftSnapshot", defaultValue: true),
                        PdfRuntimeReady: pdfRuntimeReady),
                    cancellationToken);
                if (!res.IsSuccess) return res.Error!;

                var catalogEntry = await workspaceRepository.GetCatalogEntryAsync(res.Value.SessionId, cancellationToken);
                if (catalogEntry is not null && Directory.Exists(catalogEntry.StorageDirectory))
                {
                    activeWorkspaceDirectory.SetActiveDirectory(catalogEntry.StorageDirectory);
                }

                return Result<object?>.Success(new
                {
                    sessionId = res.Value.SessionId,
                    targetDirectory = res.Value.TargetDirectory,
                    pointerFilePath = res.Value.PointerFilePath,
                    agentsMdPath = res.Value.AgentsMdPath,
                    exportedFiles = res.Value.ExportedFiles,
                    copiedUploadCount = res.Value.CopiedUploadCount,
                    draftSnapshotPath = res.Value.DraftSnapshotPath,
                    storageDirectory = catalogEntry?.StorageDirectory ?? string.Empty
                });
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

            case "taxonomy.list":
            {
                if (listTaxonomyHandler is null)
                    return Result<object?>.Success(new { subjectCount = 0, topicCount = 0, subjects = Array.Empty<object>() });

                var res = await listTaxonomyHandler.HandleAsync(
                    new ListTaxonomyQuery(
                        SubjectFilter: RpcParams.GetString(parameters, "subject"),
                        StatusFilter: RpcParams.GetString(parameters, "status")),
                    cancellationToken);
                if (!res.IsSuccess) return res.Error!;
                var subjects = res.Value;
                return Result<object?>.Success(new
                {
                    subjectCount = subjects.Count,
                    topicCount = subjects.Sum(s => s.Topics.Count),
                    subjects
                });
            }

            case "taxonomy.pruneorphans":
            {
                if (pruneOrphanTaxonomyHandler is null)
                    return Result<object?>.Success(new TaxonomyPruneResult(0, 0));

                var res = await pruneOrphanTaxonomyHandler.HandleAsync(cancellationToken);
                return RpcParams.Box(res);
            }

            default:
                return new Error("Rpc.MethodNotFound", $"Unsupported session method '{method}'.", ErrorType.NotFound);
        }
    }
}
