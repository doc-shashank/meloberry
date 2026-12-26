using System.Text.Json;
using Meloberry.Application.AgentBridge;
using Meloberry.Application.Drafting;
using Meloberry.Application.Kernel;
using Meloberry.Application.Media;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Drafting.Presets;
using Meloberry.Domain.Drafting.Scaffolding;
using Meloberry.Domain.Kernel;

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
    WorkspaceDraftSnapshot Draft,
    WorkspaceListItem? CatalogEntry);

public sealed class CreateManagedSessionHandler(
    IIdGenerator idGenerator,
    IStoragePathProvider storagePathProvider,
    IDraftRepository draftRepository,
    IWorkspaceRepository workspaceRepository,
    IPresetRepository? presetRepository = null,
    ITaxonomyRegistryStore? taxonomyRegistryStore = null)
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

        string canonicalSubject = subjectCheck.Value;
        string canonicalTopic = topicCheck.Value;
        if (taxonomyRegistryStore is not null)
        {
            var taxRes = await taxonomyRegistryStore.EnsureSubjectAndTopicAsync(canonicalSubject, canonicalTopic, cancellationToken);
            if (!taxRes.IsSuccess) return taxRes.Error!;
            canonicalSubject = taxRes.Value.SubjectName;
            canonicalTopic = taxRes.Value.TopicName;
        }

        bool hasTitle = !string.IsNullOrWhiteSpace(command.Title);
        if (hasTitle)
        {
            var titleCheck = SessionTitleValidator.ValidateOptional(command.Title, WorkspaceDraft.DefaultTitle);
            if (!titleCheck.IsSuccess) return titleCheck.Error!;
        }

        WorkflowPreset? resolvedPreset = null;
        if (!string.IsNullOrWhiteSpace(command.PresetId))
        {
            resolvedPreset = BuiltInPresetsCatalog.FindById(command.PresetId);
            if (resolvedPreset is null && presetRepository is not null)
                resolvedPreset = await presetRepository.FindCustomByIdAsync(command.PresetId.Trim(), cancellationToken);

            if (resolvedPreset is null)
                return PresetErrors.NotFound(command.PresetId.Trim());
        }

        var sessionId = idGenerator.NewSessionId();
        var sessionDir = Path.Combine(storagePathProvider.SessionsDirectory, sessionId);
        Directory.CreateDirectory(sessionDir);
        Directory.CreateDirectory(Path.Combine(sessionDir, "assets"));

        var draftRes = await draftRepository.LoadOrCreateDefaultAsync(sessionDir, cancellationToken);
        if (!draftRes.IsSuccess) return draftRes.Error!;
        var draft = draftRes.Value;

        bool hasDescription = command.Description is not null;
        var patchRes = draft.PatchMetadata(
            title: command.Title,
            hasTitle: hasTitle,
            description: command.Description,
            hasDescription: hasDescription,
            workflowMode: null,
            usePdfExtraction: null,
            allowPlaceholdersOnFinalize: null,
            sourceText: null,
            hasSourceText: false,
            subject: canonicalSubject,
            hasSubject: true,
            topic: canonicalTopic,
            hasTopic: true);
        if (!patchRes.IsSuccess) return patchRes.Error!;

        if (resolvedPreset is not null)
        {
            IReadOnlyList<BlueprintComponent> presetComponents = resolvedPreset.Components is { Count: > 0 }
                ? resolvedPreset.Components.ToList()
                : [];
            var updatedSnap = draft.ToSnapshot() with
            {
                Components = presetComponents,
                WorkingDirectory = sessionDir
            };
            draft = WorkspaceDraft.Rehydrate(updatedSnap, workingDirectoryOverride: sessionDir);
        }
        else if (command.EnsureDefaultComponent && draft.Components.Count == 0)
        {
            var addRes = draft.AddComponent(BlueprintComponentKind.Article, "Article 1");
            if (!addRes.IsSuccess) return addRes.Error!;
        }

        await draftRepository.SaveAsync(sessionDir, draft, cancellationToken);

        int articleCount = draft.Components.Count(c => c.Kind == BlueprintComponentKind.Article);
        int questionCount = draft.Components
            .Where(c => c.Kind == BlueprintComponentKind.Quiz)
            .Sum(c => c.OrderedItems?.Count ?? 0);

        await workspaceRepository.UpsertDraftSessionCatalogAsync(
            sessionId,
            draft.Title,
            draft.Description,
            sessionDir,
            articleCount,
            questionCount,
            subject: canonicalSubject,
            topic: canonicalTopic,
            cancellationToken: cancellationToken);

        if (command.GuiProcessId.HasValue)
            await workspaceRepository.SetGuiActiveSessionHintAsync(sessionId, command.GuiProcessId.Value, cancellationToken);

        var entry = await workspaceRepository.GetCatalogEntryAsync(sessionId, cancellationToken);
        var snapshot = draft.ToSnapshot() with { WorkingDirectory = sessionDir };
        return new CreateManagedSessionResponse(sessionId, sessionDir, snapshot, entry);
    }
}

public sealed record CheckoutAgentWorkbenchCommand(
    string? SessionId,
    string TargetDirectory,
    bool CopyUploads = true,
    bool CopyDraftSnapshot = true,
    bool PdfRuntimeReady = true);

public sealed record CheckoutAgentWorkbenchResponse(
    string SessionId,
    string TargetDirectory,
    string PointerFilePath,
    string AgentsMdPath,
    IReadOnlyList<string> ExportedFiles,
    int CopiedUploadCount,
    string? DraftSnapshotPath);

public sealed class CheckoutAgentWorkbenchHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IStoragePathProvider storagePathProvider,
    ManagedSessionResolver sessionResolver,
    IWorkspaceRepository workspaceRepository,
    IDraftRepository draftRepository,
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

        var pointerPath = sessionResolver.WritePointerFile(fullTarget, sessionId);

        var sessionHeader = BuildManagedSessionAgentSection(sessionId, catalogEntry?.Title);
        var extraSections = new List<string>
        {
            sessionHeader,
            AgentsMdRenderer.BuildLiveCliWorkflowSection(command.PdfRuntimeReady)
        };

        var docsRes = await exportWorkspaceDocsHandler.HandleAsync(
            new ExportWorkspaceDocsCommand(
                WorkspacePath: fullTarget,
                OutputFilePath: Path.Combine(fullTarget, "AGENTS.md"),
                ExtraSections: extraSections,
                PdfRuntimeReady: command.PdfRuntimeReady),
            cancellationToken);
        if (!docsRes.IsSuccess)
            return docsRes.Error!;

        int copiedUploads = 0;
        if (command.CopyUploads && uploadVaultStore is not null)
        {
            var uploadsOutDir = Path.Combine(fullTarget, "uploads");
            copiedUploads = await uploadVaultStore.MaterializeSessionUploadsToDirectoryAsync(sessionId, uploadsOutDir, cancellationToken);
        }

        string? draftSnapshotPath = null;
        if (command.CopyDraftSnapshot && Directory.Exists(resolvedRes.Value.StorageDirectory))
        {
            var draftRes = await draftRepository.LoadOrCreateDefaultAsync(resolvedRes.Value.StorageDirectory, cancellationToken);
            if (draftRes.IsSuccess)
            {
                draftSnapshotPath = Path.Combine(fullTarget, "session-draft.snapshot.json");
                var json = JsonSerializer.Serialize(draftRes.Value.ToSnapshot(), MeloberryJsonOptions.LenientCamelCase);
                await File.WriteAllTextAsync(draftSnapshotPath, json, cancellationToken);
            }
        }

        return new CheckoutAgentWorkbenchResponse(
            SessionId: sessionId,
            TargetDirectory: fullTarget,
            PointerFilePath: pointerPath,
            AgentsMdPath: docsRes.Value.WrittenPath,
            ExportedFiles: docsRes.Value.ExportedFiles,
            CopiedUploadCount: copiedUploads,
            DraftSnapshotPath: draftSnapshotPath);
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
            - Run `mby` commands from this folder (the `.meloberry-session` pointer is picked up automatically), or pass `--session {sessionId}` explicitly from anywhere.
            - Any files inside `./uploads/` or `session-draft.snapshot.json` are read-only copies for inspection. Use `mby draft ...`, `mby media upload <file> --session {sessionId}`, and `mby draft finalize --session {sessionId}` to mutate and rebuild the session in place.
            """;
    }
}

public sealed record PullSessionMetadataCommand(
    string? SessionId,
    string OutputDirectory,
    bool IncludeUploads = false);

public sealed record PullSessionMetadataResponse(
    string SessionId,
    string OutputDirectory,
    string MetadataFilePath,
    string? DraftFilePath,
    int CopiedUploadCount);

public sealed class PullSessionMetadataHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IStoragePathProvider storagePathProvider,
    ManagedSessionResolver sessionResolver,
    IWorkspaceRepository workspaceRepository,
    IDraftRepository draftRepository,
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

        WorkspaceDraftSnapshot? draftSnapshot = null;
        string? draftFilePath = null;
        if (Directory.Exists(resolvedRes.Value.StorageDirectory))
        {
            var draftRes = await draftRepository.LoadOrCreateDefaultAsync(resolvedRes.Value.StorageDirectory, cancellationToken);
            if (draftRes.IsSuccess)
            {
                draftSnapshot = draftRes.Value.ToSnapshot();
                draftFilePath = Path.Combine(outDir, "draft.json");
                await File.WriteAllTextAsync(
                    draftFilePath,
                    JsonSerializer.Serialize(draftSnapshot, MeloberryJsonOptions.LenientCamelCase),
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

        var metadataFilePath = Path.Combine(outDir, "session-metadata.json");
        var metadataEnvelope = new
        {
            sessionId,
            catalog = entry,
            uploads,
            draft = draftSnapshot
        };
        await File.WriteAllTextAsync(
            metadataFilePath,
            JsonSerializer.Serialize(metadataEnvelope, MeloberryJsonOptions.LenientCamelCase),
            cancellationToken);

        return new PullSessionMetadataResponse(
            SessionId: sessionId,
            OutputDirectory: outDir,
            MetadataFilePath: metadataFilePath,
            DraftFilePath: draftFilePath,
            CopiedUploadCount: copiedUploads);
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
