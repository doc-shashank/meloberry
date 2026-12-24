using Meloberry.Application.Drafting;
using Meloberry.Application.Kernel;
using Meloberry.Application.Packaging;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Drafting.Scaffolding;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Orchestration;

public sealed record OpenPackageForEditingCommand(
    string PackagePath,
    string? WorkingDirectory = null,
    bool ActivateAgentBridge = false,
    bool IncludeMelomgGuidance = true,
    bool MelomgRuntimeReady = true);

public sealed record OpenPackageForEditingResponse(
    string WorkspacePath,
    string ImportedWorkspaceId,
    string ImportedKind,
    WorkspaceDraftSnapshot Draft,
    int CopiedAssetCount,
    string? AgentsMdPath = null,
    bool CliResolved = false,
    string? CliPath = null);

public sealed class OpenPackageForEditingHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IPackageExporter packageExporter,
    IWorkspaceRepository workspaceRepository,
    IDraftRepository draftRepository,
    ActivateWorkspaceHandler? activateWorkspaceHandler = null,
    IStoragePathProvider? storagePathProvider = null,
    IIdGenerator? idGenerator = null)
{
    public async Task<Result<OpenPackageForEditingResponse>> HandleAsync(
        OpenPackageForEditingCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (string.IsNullOrWhiteSpace(command.PackagePath))
            return new Error("Package.InvalidExtension", "Package path cannot be empty. Provide a .mbypkg file.", ErrorType.Validation);

        var rawPkg = command.PackagePath.Trim();
        var fullPkgPath = Path.IsPathRooted(rawPkg)
            ? Path.GetFullPath(rawPkg)
            : Path.GetFullPath(Path.Combine(workingDirectoryProvider.GetCurrentDirectory(), rawPkg));

        if (!string.Equals(Path.GetExtension(fullPkgPath), ".mbypkg", StringComparison.OrdinalIgnoreCase))
        {
            return new Error(
                "Package.InvalidExtension",
                $"Only .mbypkg package files can be opened for editing (got '{Path.GetFileName(fullPkgPath)}').",
                ErrorType.Validation);
        }

        if (!workingDirectoryProvider.FileExists(fullPkgPath))
            return new Error("Package.NotFound", $"Package '{fullPkgPath}' was not found.", ErrorType.NotFound);

        string workDir;
        string? managedSessionId = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(command.WorkingDirectory))
            {
                workDir = Path.TrimEndingDirectorySeparator(workingDirectoryProvider.NormalizeDirectoryPath(command.WorkingDirectory));
            }
            else if (storagePathProvider is not null && idGenerator is not null)
            {
                managedSessionId = idGenerator.NewSessionId();
                workDir = Path.Combine(storagePathProvider.SessionsDirectory, managedSessionId);
            }
            else
            {
                workDir = Path.Combine(workingDirectoryProvider.GetCurrentDirectory(), ".meloberry", $"edit_{Guid.NewGuid():N}"[..13]);
            }
            Directory.CreateDirectory(workDir);
        }
        catch (Exception ex)
        {
            return DraftErrors.InvalidPath(command.WorkingDirectory ?? string.Empty, ex.Message);
        }

        var importStageDir = Path.Combine(workDir, ".meloberry", $"import_{Guid.NewGuid():N}"[..15]);
        Directory.CreateDirectory(importStageDir);

        string? importedId = null;
        string? importedKind = null;
        try
        {
            var importRes = await packageExporter.ImportPackageAsync(fullPkgPath, importStageDir, applyGlobalLayouts: false, cancellationToken: cancellationToken);
            if (!importRes.IsSuccess)
                return importRes.Error!;

            importedId = importRes.Value.Workspace.Id;
            importedKind = importRes.Value.Workspace.Kind;
            var storageDir = importRes.Value.Workspace.StorageDirectory;

            int copiedAssets = DraftAssetMaterializer.CopyWorkspaceAssetsDirectory(storageDir, workDir);

            WorkspaceDraft projectedDraft;
            if (string.Equals(importedKind, "session", StringComparison.OrdinalIgnoreCase))
            {
                var sessionCtx = await workspaceRepository.FindSessionAsync(importedId, cancellationToken);
                if (sessionCtx is null)
                    return new Error("Package.ImportLoadFailed", $"Imported session '{importedId}' could not be loaded.", ErrorType.Failure);
                projectedDraft = WorkspaceToDraftProjector.ProjectSession(sessionCtx.Session, workDir);
            }
            else
            {
                return new Error("Package.UnsupportedKind", $"Unsupported imported workspace kind '{importedKind}'.", ErrorType.Validation);
            }

            await draftRepository.SaveAsync(workDir, projectedDraft, cancellationToken);

            if (managedSessionId is not null)
            {
                int articleCount = projectedDraft.Components.Count(c => c.Kind == BlueprintComponentKind.Article);
                int questionCount = projectedDraft.Components.Where(c => c.Kind == BlueprintComponentKind.Quiz).Sum(c => c.OrderedItems?.Count ?? 0);
                await workspaceRepository.UpsertDraftSessionCatalogAsync(
                    managedSessionId,
                    projectedDraft.Title,
                    projectedDraft.Description,
                    workDir,
                    articleCount,
                    questionCount,
                    cancellationToken);
            }

            // Clean up the temporary imported workspace entry before optional activation.
            await OrchestrationWorkspaceCleanup.CleanupImportedWorkspaceAsync(
                workspaceRepository,
                importedId,
                tempDirectory: null);
            importedId = null;

            string? agentsMdPath = null;
            bool cliResolved = false;
            string? cliPath = null;
            WorkspaceDraftSnapshot finalSnapshot;

            if (command.ActivateAgentBridge && activateWorkspaceHandler is not null)
            {
                var actRes = await activateWorkspaceHandler.HandleAsync(
                    new ActivateWorkspaceCommand(
                        WorkspacePath: workDir,
                        EnsureDefaultComponent: false,
                        EmitSignal: false,
                        WriteAgentsMd: true,
                        IncludeMelomgGuidance: command.IncludeMelomgGuidance,
                        MelomgRuntimeReady: command.MelomgRuntimeReady,
                        SourcePackagePath: fullPkgPath),
                    cancellationToken);
                if (!actRes.IsSuccess)
                    return actRes.Error!;

                agentsMdPath = actRes.Value.AgentsMdPath;
                cliResolved = actRes.Value.CliResolved;
                cliPath = actRes.Value.CliPath;
                finalSnapshot = actRes.Value.Draft;
            }
            else
            {
                bool agentsExists = workingDirectoryProvider.FileExists(Path.Combine(workDir, "AGENTS.md"));
                finalSnapshot = projectedDraft.ToSnapshot(agentsMdExistsOverride: agentsExists) with { WorkingDirectory = workDir };
            }

            return new OpenPackageForEditingResponse(
                WorkspacePath: workDir,
                ImportedWorkspaceId: importRes.Value.Workspace.Id,
                ImportedKind: importedKind,
                Draft: finalSnapshot,
                CopiedAssetCount: copiedAssets,
                AgentsMdPath: agentsMdPath,
                CliResolved: cliResolved,
                CliPath: cliPath);
        }
        finally
        {
            await OrchestrationWorkspaceCleanup.CleanupImportedWorkspaceAsync(
                workspaceRepository,
                importedId,
                importStageDir);
        }
    }
}
