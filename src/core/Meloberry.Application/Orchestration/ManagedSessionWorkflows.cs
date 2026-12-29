using System.Text.Json;
using Meloberry.Application.AgentBridge;
using Meloberry.Application.Analytics;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Kernel;
using Meloberry.Application.Media;
using Meloberry.Application.Workspaces;
using Meloberry.Application.Workspaces.Presets;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Workspaces;
using Meloberry.Domain.Workspaces.Presets;

namespace Meloberry.Application.Orchestration;

public sealed record CreateManagedSessionCommand(
    string? Title = null,
    string? Description = null,
    string? PresetId = null,
    bool EnsureDefaultComponent = false,
    int? GuiProcessId = null,
    string? Subject = null,
    string? Topic = null);

public sealed record CreateManagedSessionResponse(
    string SessionId,
    string StorageDirectory,
    SessionEditorSnapshot Session,
    WorkspaceListItem? CatalogEntry);

public sealed class CreateManagedSessionHandler(
    IIdGenerator idGenerator,
    IStoragePathProvider storagePathProvider,
    IWorkspaceRepository workspaceRepository,
    IPresetRepository? presetRepository = null,
    ITaxonomyRegistryStore? taxonomyRegistryStore = null,
    IContentSpecRegistry? contentSpecRegistry = null)
{
    public async Task<Result<CreateManagedSessionResponse>> HandleAsync(
        CreateManagedSessionCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var subjectCheck = TaxonomyNameValidator.ValidateRequired(command.Subject, "subject");
        if (!subjectCheck.IsSuccess) return subjectCheck.Error!;
        var topicCheck = TaxonomyNameValidator.ValidateRequired(command.Topic, "topic");
        if (!topicCheck.IsSuccess) return topicCheck.Error!;

        string sessionTitle = SessionAuthoringErrors.DefaultTitle;
        if (!string.IsNullOrWhiteSpace(command.Title))
        {
            var titleCheck = SessionTitleValidator.ValidateOptional(command.Title, SessionAuthoringErrors.DefaultTitle);
            if (!titleCheck.IsSuccess) return titleCheck.Error!;
            sessionTitle = titleCheck.Value;
        }

        var descCheck = SessionDescriptionValidator.ValidateOptional(command.Description);
        if (!descCheck.IsSuccess) return descCheck.Error!;
        string normalizedDescription = descCheck.Value;

        WorkflowPreset? resolvedPreset = null;
        if (!string.IsNullOrWhiteSpace(command.PresetId))
        {
            resolvedPreset = BuiltInPresetsCatalog.FindById(command.PresetId);
            if (resolvedPreset is null && presetRepository is not null)
                resolvedPreset = await presetRepository.FindCustomByIdAsync(command.PresetId.Trim(), cancellationToken);

            if (resolvedPreset is null)
                return PresetErrors.NotFound(command.PresetId.Trim());

            if (!resolvedPreset.IsBuiltIn && contentSpecRegistry is not null)
            {
                var presetCheck = new PresetValidator(contentSpecRegistry).ValidateWorkflowPreset(resolvedPreset, requireCustomIdProtection: true);
                if (!presetCheck.IsSuccess)
                    return presetCheck.Error!;
            }
        }

        string canonicalSubject = subjectCheck.Value;
        string canonicalTopic = topicCheck.Value;
        if (taxonomyRegistryStore is not null)
        {
            var taxRes = await taxonomyRegistryStore.EnsureSubjectAndTopicAsync(canonicalSubject, canonicalTopic, cancellationToken);
            if (!taxRes.IsSuccess) return taxRes.Error!;
            canonicalSubject = taxRes.Value.SubjectName;
            canonicalTopic = taxRes.Value.TopicName;
        }

        var sessionId = idGenerator.NewSessionId();
        var sessionDir = Path.Combine(storagePathProvider.SessionsDirectory, sessionId);
        Directory.CreateDirectory(sessionDir);
        Directory.CreateDirectory(Path.Combine(sessionDir, "assets"));

        var components = new List<SessionComponent>();
        var pendingSpecs = new List<PendingSpecItem>();

        if (resolvedPreset is not null)
        {
            ApplyPresetHandler.BuildPresetComponents(
                sessionId,
                sessionDir,
                resolvedPreset.Components ?? [],
                components,
                pendingSpecs);
        }
        else if (command.EnsureDefaultComponent)
        {
            var defaultArticle = SessionComponent.CreateArticle("a1", sessionId, 1);
            defaultArticle.SetTitle("Article 1");
            components.Add(defaultArticle);
        }

        var session = StudySession.Rehydrate(
            sessionId,
            sessionDir,
            components.FirstOrDefault()?.Id,
            components,
            sessionTitle,
            normalizedDescription,
            canonicalSubject,
            canonicalTopic);

        var studioMeta = new SessionStudioMetadata();
        await workspaceRepository.SaveSessionDocumentAsync(session, pendingSpecs, studioMeta, cancellationToken);

        if (command.GuiProcessId.HasValue)
            await workspaceRepository.SetGuiActiveSessionHintAsync(sessionId, command.GuiProcessId.Value, cancellationToken);

        var entry = await workspaceRepository.GetCatalogEntryAsync(sessionId, cancellationToken);
        var snapshot = SessionDocumentProjector.ProjectSnapshot(
            new SessionDocumentContext(session, pendingSpecs, studioMeta, sessionDir),
            agentsMdExists: false);
        return new CreateManagedSessionResponse(sessionId, sessionDir, snapshot, entry);
    }
}

public sealed record CheckoutAgentWorkbenchCommand(
    string? SessionId,
    string TargetDirectory,
    bool CopyUploads = true,
    bool CopySessionJson = true,
    bool PdfRuntimeReady = true,
    bool Force = false);

public sealed record CheckoutAgentWorkbenchResponse(
    string SessionId,
    string TargetDirectory,
    string PointerFilePath,
    string AgentsMdPath,
    IReadOnlyList<string> ExportedFiles,
    int CopiedUploadCount,
    string? SessionJsonPath);

public sealed class CheckoutAgentWorkbenchHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IStoragePathProvider storagePathProvider,
    ManagedSessionResolver sessionResolver,
    IWorkspaceRepository workspaceRepository,
    ExportWorkspaceDocsHandler exportWorkspaceDocsHandler,
    IUploadVaultStore? uploadVaultStore = null)
{
    public async Task<Result<CheckoutAgentWorkbenchResponse>> HandleAsync(
        CheckoutAgentWorkbenchCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (string.IsNullOrWhiteSpace(command.TargetDirectory))
            return new Error("Session.InvalidDirectory", "Target workbench directory cannot be empty.", ErrorType.Validation);

        var resolvedRes = await sessionResolver.ResolveTargetSessionAsync(
            explicitSessionId: command.SessionId,
            workingDirectory: null,
            cancellationToken: cancellationToken);
        if (!resolvedRes.IsSuccess)
            return resolvedRes.Error!;

        var sessionId = resolvedRes.Value.SessionId;
        var catalogEntry = await workspaceRepository.GetCatalogEntryAsync(sessionId, cancellationToken);
        if (catalogEntry is null && !Directory.Exists(resolvedRes.Value.StorageDirectory))
            return SessionErrors.NotFound(sessionId);

        var fullTarget = Path.TrimEndingDirectorySeparator(workingDirectoryProvider.NormalizeDirectoryPath(command.TargetDirectory));
        var dirCheck = ValidateSafeOutputDirectory(fullTarget, storagePathProvider.SessionsDirectory, "checkout an agent workbench");
        if (!dirCheck.IsSuccess)
            return dirCheck.Error!;

        var plannedSessionJson = Path.Combine(fullTarget, "session.json");
        var plannedAgentsMd = Path.Combine(fullTarget, "AGENTS.md");
        if (!command.Force)
        {
            if (command.CopySessionJson && File.Exists(plannedSessionJson))
            {
                return new Error(
                    "File.AlreadyExists",
                    $"Target file '{plannedSessionJson}' already exists.",
                    ErrorType.Validation,
                    Hint: "Pass '--force' to overwrite existing files.");
            }
            if (File.Exists(plannedAgentsMd))
            {
                return new Error(
                    "File.AlreadyExists",
                    $"Target file '{plannedAgentsMd}' already exists.",
                    ErrorType.Validation,
                    Hint: "Pass '--force' to overwrite existing files.");
            }
        }

        var sessionHeader = BuildManagedSessionAgentSection(sessionId, catalogEntry?.Title);
        var extraSections = new List<string>
        {
            sessionHeader,
            AgentsMdRenderer.BuildLiveCliWorkflowSection(command.PdfRuntimeReady)
        };

        var docsRes = await exportWorkspaceDocsHandler.HandleAsync(
            new ExportWorkspaceDocsCommand(
                WorkspacePath: fullTarget,
                OutputFilePath: plannedAgentsMd,
                ExtraSections: extraSections,
                PdfRuntimeReady: command.PdfRuntimeReady,
                Force: command.Force),
            cancellationToken);
        if (!docsRes.IsSuccess)
            return docsRes.Error!;

        var pointerPath = sessionResolver.WritePointerFile(fullTarget, sessionId);

        int copiedUploads = 0;
        if (command.CopyUploads && uploadVaultStore is not null)
        {
            var uploadsOutDir = Path.Combine(fullTarget, "uploads");
            copiedUploads = await uploadVaultStore.MaterializeSessionUploadsToDirectoryAsync(sessionId, uploadsOutDir, cancellationToken);
        }

        string? sessionJsonPath = null;
        if (command.CopySessionJson)
        {
            var doc = await workspaceRepository.LoadSessionDocumentAsync(sessionId, cancellationToken);
            if (doc is not null)
            {
                sessionJsonPath = Path.Combine(fullTarget, "session.json");
                var json = WorkspaceIrProjector.ProjectSessionToIrJson(doc.Session, doc.PendingSpecs);
                await File.WriteAllTextAsync(sessionJsonPath, json, cancellationToken);
            }
        }

        return new CheckoutAgentWorkbenchResponse(
            SessionId: sessionId,
            TargetDirectory: fullTarget,
            PointerFilePath: pointerPath,
            AgentsMdPath: docsRes.Value.WrittenPath,
            ExportedFiles: docsRes.Value.ExportedFiles,
            CopiedUploadCount: copiedUploads,
            SessionJsonPath: sessionJsonPath);
    }

    internal static Result ValidateSafeOutputDirectory(string fullTarget, string sessionsDirectory, string operationDescription)
    {
        if (File.Exists(fullTarget))
        {
            return new Error(
                "Session.InvalidDirectory",
                $"Output path '{fullTarget}' is an existing file, not a directory.",
                ErrorType.Validation);
        }

        if (PathConfinement.IsSameOrInsideDirectory(sessionsDirectory, fullTarget))
        {
            return new Error(
                "Session.ProtectedStorage",
                $"Cannot {operationDescription} inside Meloberry's managed LocalAppData sessions directory.",
                ErrorType.Validation,
                Hint: "Choose any disposable folder outside LocalAppData (for example: './agent-workbench').");
        }

        try
        {
            Directory.CreateDirectory(fullTarget);
        }
        catch (IOException ex)
        {
            return new Error(
                "Session.InvalidDirectory",
                $"Cannot create output directory '{fullTarget}': {ex.Message}",
                ErrorType.Validation);
        }

        return Result.Success();
    }

    private static string BuildManagedSessionAgentSection(string sessionId, string? title)
    {
        var label = string.IsNullOrWhiteSpace(title) ? sessionId : $"{title} ({sessionId})";
        return $"""
            ## Managed Session Target

            This disposable workbench is linked via `.meloberry-session` to managed session **{label}**.
            - Canonical session metadata lives safely inside Meloberry's managed AppData store; **do not edit internal AppData `.db` files directly**.
            - Run `mby` commands from this folder (the `.meloberry-session` pointer is picked up automatically), or pass `{sessionId}` explicitly from anywhere.
            - Edit `./session.json` (or regenerate it via `python build_study.py`), validate with `mby check ./session.json --json`, save in place via `mby session save ./session.json --session {sessionId} --json`, or compile directly via `mby build ./session.json --session {sessionId} --all-themes --verify --json`.
            """;
    }
}

public sealed record PullSessionMetadataCommand(
    string? SessionId,
    string OutputDirectory,
    bool IncludeUploads = false,
    bool Force = false,
    bool CopySessionJson = true);

public sealed record PullSessionMetadataResponse(
    string SessionId,
    string OutputDirectory,
    string MetadataFilePath,
    string? SessionJsonPath,
    int CopiedUploadCount);

public sealed class PullSessionMetadataHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IStoragePathProvider storagePathProvider,
    ManagedSessionResolver sessionResolver,
    IWorkspaceRepository workspaceRepository,
    IUploadVaultStore? uploadVaultStore = null)
{
    public async Task<Result<PullSessionMetadataResponse>> HandleAsync(
        PullSessionMetadataCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (string.IsNullOrWhiteSpace(command.OutputDirectory))
            return new Error("Session.InvalidDirectory", "Output directory cannot be empty.", ErrorType.Validation);

        var resolvedRes = await sessionResolver.ResolveTargetSessionAsync(
            explicitSessionId: command.SessionId,
            workingDirectory: null,
            cancellationToken: cancellationToken);
        if (!resolvedRes.IsSuccess)
            return resolvedRes.Error!;

        var sessionId = resolvedRes.Value.SessionId;
        var entry = await workspaceRepository.GetCatalogEntryAsync(sessionId, cancellationToken);
        if (entry is null && !Directory.Exists(resolvedRes.Value.StorageDirectory))
            return SessionErrors.NotFound(sessionId);

        var outDir = Path.TrimEndingDirectorySeparator(workingDirectoryProvider.NormalizeDirectoryPath(command.OutputDirectory));
        var dirCheck = CheckoutAgentWorkbenchHandler.ValidateSafeOutputDirectory(outDir, storagePathProvider.SessionsDirectory, "pull session metadata");
        if (!dirCheck.IsSuccess)
            return dirCheck.Error!;

        var metadataFilePath = Path.Combine(outDir, "session-metadata.json");
        var plannedSessionJson = Path.Combine(outDir, "session.json");
        if (!command.Force)
        {
            if (command.CopySessionJson && File.Exists(plannedSessionJson))
            {
                return new Error(
                    "File.AlreadyExists",
                    $"Target file '{plannedSessionJson}' already exists.",
                    ErrorType.Validation,
                    Hint: "Pass '--force' to overwrite existing files.");
            }
            if (File.Exists(metadataFilePath))
            {
                return new Error(
                    "File.AlreadyExists",
                    $"Target file '{metadataFilePath}' already exists.",
                    ErrorType.Validation,
                    Hint: "Pass '--force' to overwrite existing files.");
            }
        }

        string? sessionJsonPath = null;
        SessionEditorSnapshot? editorSnapshot = null;
        var doc = await workspaceRepository.LoadSessionDocumentAsync(sessionId, cancellationToken);
        if (doc is not null)
        {
            editorSnapshot = SessionDocumentProjector.ProjectSnapshot(doc);
            if (command.CopySessionJson)
            {
                sessionJsonPath = plannedSessionJson;
                await File.WriteAllTextAsync(
                    sessionJsonPath,
                    WorkspaceIrProjector.ProjectSessionToIrJson(doc.Session, doc.PendingSpecs),
                    cancellationToken);
            }
        }

        IReadOnlyList<SessionUploadLink> uploads = uploadVaultStore is not null
            ? await uploadVaultStore.ListSessionUploadsAsync(sessionId, cancellationToken)
            : [];

        int copiedUploads = 0;
        if (command.IncludeUploads && uploadVaultStore is not null && uploads.Count > 0)
        {
            copiedUploads = await uploadVaultStore.MaterializeSessionUploadsToDirectoryAsync(
                sessionId,
                Path.Combine(outDir, "uploads"),
                cancellationToken);
        }

        var metadataEnvelope = new
        {
            sessionId,
            catalog = entry,
            uploads,
            session = editorSnapshot
        };
        await File.WriteAllTextAsync(
            metadataFilePath,
            JsonSerializer.Serialize(metadataEnvelope, MeloberryJsonOptions.LenientCamelCase),
            cancellationToken);

        return new PullSessionMetadataResponse(
            SessionId: sessionId,
            OutputDirectory: outDir,
            MetadataFilePath: metadataFilePath,
            SessionJsonPath: sessionJsonPath,
            CopiedUploadCount: copiedUploads);
    }
}

public sealed class DeleteManagedSessionHandler(
    IWorkspaceRepository workspaceRepository,
    IReviewScheduleStore? reviewScheduleStore = null)
{
    public async Task<Result> HandleAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        var idCheck = SessionIdValidator.Validate(sessionId);
        if (!idCheck.IsSuccess)
            return idCheck.Error!;

        var validId = idCheck.Value;
        var existing = await workspaceRepository.GetCatalogEntryAsync(validId, cancellationToken);
        if (existing is null)
            return SessionErrors.NotFound(validId);

        await workspaceRepository.DeleteSessionAsync(validId, cancellationToken);
        if (reviewScheduleStore is not null)
            await reviewScheduleStore.DeleteWorkspaceDataAsync(validId, cancellationToken);

        return Result.Success();
    }
}

public sealed record UploadSessionAssetCommand(
    string? SessionId,
    string SourceFilePath,
    string Role = "source",
    bool OptimizeImage = false,
    int MaxDimensionPx = 1920,
    int JpegQuality = 85);

public sealed class UploadSessionAssetHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    ManagedSessionResolver sessionResolver,
    IWorkspaceRepository workspaceRepository,
    IUploadVaultStore uploadVaultStore,
    IImageProcessor? imageProcessor = null)
{
    public async Task<Result> ValidateAttachSourceAsync(
        string sourceFilePath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sourceFilePath))
            return new Error("Cli.InvalidArgs", "Option '--attach-source' cannot be empty or whitespace.", ErrorType.Validation);

        var resolved = workingDirectoryProvider.ResolvePath(sourceFilePath.Trim());
        if (Directory.Exists(resolved))
            return new Error("Cli.InvalidPath", $"Expected a file path for '--attach-source', but '{sourceFilePath}' is a directory.", ErrorType.Validation);
        if (!File.Exists(resolved))
            return new Error("Vault.FileNotFound", $"Attached source file '{sourceFilePath}' was not found.", ErrorType.NotFound);

        return await uploadVaultStore.ValidateIngestFileAsync(resolved, cancellationToken);
    }

    public async Task<Result<VaultIngestResult>> HandleAsync(
        UploadSessionAssetCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (string.IsNullOrWhiteSpace(command.SourceFilePath))
            return new Error("Vault.EmptyPath", "Source file path cannot be empty.", ErrorType.Validation);

        var normalizedRole = (command.Role ?? string.Empty).Trim().ToLowerInvariant();
        if (normalizedRole is not ("source" or "asset"))
            return new Error("Media.InvalidRole", $"Invalid upload role '{command.Role}'. Allowed values: 'source', 'asset'.", ErrorType.Validation);

        var resolvedRes = await sessionResolver.ResolveTargetSessionAsync(
            explicitSessionId: command.SessionId,
            workingDirectory: null,
            cancellationToken: cancellationToken);
        if (!resolvedRes.IsSuccess)
            return resolvedRes.Error!;

        var sessionId = resolvedRes.Value.SessionId;
        var entry = await workspaceRepository.GetCatalogEntryAsync(sessionId, cancellationToken);
        if (entry is null && !Directory.Exists(resolvedRes.Value.StorageDirectory))
            return SessionErrors.NotFound(sessionId);

        var fullSource = Path.IsPathRooted(command.SourceFilePath.Trim())
            ? Path.GetFullPath(command.SourceFilePath.Trim())
            : Path.GetFullPath(Path.Combine(workingDirectoryProvider.GetCurrentDirectory(), command.SourceFilePath.Trim()));

        string effectiveSource = fullSource;
        string? optTempDir = null;
        try
        {
            if (command.OptimizeImage &&
                imageProcessor is { IsSupported: true } &&
                File.Exists(fullSource))
            {
                optTempDir = Path.Combine(Path.GetTempPath(), $"mby_upload_opt_{Guid.NewGuid():N}");
                Directory.CreateDirectory(optTempDir);
                var optRes = await imageProcessor.OptimizeImageAsync(
                    fullSource,
                    optTempDir,
                    new ImageOptimizationOptions(
                        MaxDimensionPx: Math.Clamp(command.MaxDimensionPx, 256, 8192),
                        JpegQuality: Math.Clamp(command.JpegQuality, 40, 100)),
                    cancellationToken);
                if (optRes.IsSuccess && optRes.Value.WasModified && File.Exists(optRes.Value.OutputFilePath))
                    effectiveSource = optRes.Value.OutputFilePath;
            }

            var ingestRes = await uploadVaultStore.IngestFileAsync(
                effectiveSource,
                sessionId: sessionId,
                role: string.IsNullOrWhiteSpace(command.Role) ? "source" : command.Role.Trim(),
                cancellationToken: cancellationToken);

            if (!ingestRes.IsSuccess)
                return ingestRes.Error!;

            if (string.Equals(ingestRes.Value.MediaKind, "image", StringComparison.OrdinalIgnoreCase) &&
                Directory.Exists(resolvedRes.Value.StorageDirectory))
            {
                var assetsDir = Path.Combine(resolvedRes.Value.StorageDirectory, "assets");
                Directory.CreateDirectory(assetsDir);
                var sessionCopyPath = Path.Combine(assetsDir, ingestRes.Value.AssetAlias);
                if (!File.Exists(sessionCopyPath) && File.Exists(ingestRes.Value.VaultFilePath))
                    File.Copy(ingestRes.Value.VaultFilePath, sessionCopyPath, overwrite: false);
            }

            return ingestRes;
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(optTempDir) && Directory.Exists(optTempDir))
            {
                try { Directory.Delete(optTempDir, recursive: true); } catch { }
            }
        }
    }
}

public sealed class CleanupUploadVaultHandler(IUploadVaultStore uploadVaultStore)
{
    public Task<VaultCleanupResult> HandleAsync(CancellationToken cancellationToken = default) =>
        uploadVaultStore.PruneOrphanedAssetsAsync(cancellationToken);
}
