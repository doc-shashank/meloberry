using Meloberry.Application.Abstractions;
using Meloberry.Domain.Common;
using Meloberry.Domain.Drafts;

namespace Meloberry.Application.UseCases.Drafts;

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
    string? ControlBatPath = null,
    bool CliResolved = false,
    string? CliPath = null);

public sealed class OpenPackageForEditingHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IPackageExporter packageExporter,
    IWorkspaceRepository workspaceRepository,
    IDraftRepository draftRepository,
    ActivateWorkspaceHandler? activateWorkspaceHandler = null)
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
        try
        {
            workDir = !string.IsNullOrWhiteSpace(command.WorkingDirectory)
                ? Path.TrimEndingDirectorySeparator(workingDirectoryProvider.NormalizeDirectoryPath(command.WorkingDirectory))
                : Path.Combine(workingDirectoryProvider.GetCurrentDirectory(), ".meloberry", $"edit_{Guid.NewGuid():N}"[..13]);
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
            var importRes = await packageExporter.ImportPackageAsync(fullPkgPath, importStageDir, cancellationToken);
            if (!importRes.IsSuccess)
                return importRes.Error!;

            importedId = importRes.Value.Workspace.Id;
            importedKind = importRes.Value.Workspace.Kind;
            var storageDir = importRes.Value.Workspace.StorageDirectory;

            int copiedAssets = CopyAssetsToWorkspace(storageDir, workDir);

            WorkspaceDraft projectedDraft;
            if (string.Equals(importedKind, "session", StringComparison.OrdinalIgnoreCase))
            {
                var sessionCtx = await workspaceRepository.FindSessionAsync(importedId, cancellationToken);
                if (sessionCtx is null)
                    return new Error("Package.ImportLoadFailed", $"Imported session '{importedId}' could not be loaded.", ErrorType.Failure);
                projectedDraft = WorkspaceToDraftProjector.ProjectSession(sessionCtx.Session, workDir);
            }
            else if (string.Equals(importedKind, "quiz", StringComparison.OrdinalIgnoreCase))
            {
                var quizCtx = await workspaceRepository.FindQuizContainerAsync(importedId, cancellationToken);
                if (quizCtx is null)
                    return new Error("Package.ImportLoadFailed", $"Imported quiz '{importedId}' could not be loaded.", ErrorType.Failure);
                projectedDraft = WorkspaceToDraftProjector.ProjectQuiz(quizCtx.Quiz, workDir);
            }
            else
            {
                return new Error("Package.UnsupportedKind", $"Unsupported imported workspace kind '{importedKind}'.", ErrorType.Validation);
            }

            await draftRepository.SaveAsync(workDir, projectedDraft, cancellationToken);

            // Clean up the temporary imported workspace entry before optional activation.
            await CleanupTemporaryImportedWorkspaceAsync(importedId, importedKind, cancellationToken);
            importedId = null;

            string? agentsMdPath = null;
            string? controlBatPath = null;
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
                        MelomgRuntimeReady: command.MelomgRuntimeReady),
                    cancellationToken);
                if (!actRes.IsSuccess)
                    return actRes.Error!;

                agentsMdPath = actRes.Value.AgentsMdPath;
                controlBatPath = actRes.Value.ControlBatPath;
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
                ControlBatPath: controlBatPath,
                CliResolved: cliResolved,
                CliPath: cliPath);
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(importedId) && !string.IsNullOrWhiteSpace(importedKind))
            {
                try { await CleanupTemporaryImportedWorkspaceAsync(importedId, importedKind, CancellationToken.None); }
                catch { }
            }

            if (Directory.Exists(importStageDir))
            {
                try { Directory.Delete(importStageDir, recursive: true); }
                catch { }
            }
        }
    }

    private async Task CleanupTemporaryImportedWorkspaceAsync(string id, string kind, CancellationToken ct)
    {
        if (string.Equals(kind, "session", StringComparison.OrdinalIgnoreCase))
            await workspaceRepository.DeleteSessionAsync(id, ct);
        else if (string.Equals(kind, "quiz", StringComparison.OrdinalIgnoreCase))
            await workspaceRepository.DeleteQuizAsync(id, ct);
    }

    private static int CopyAssetsToWorkspace(string sourceStorageDir, string targetWorkspaceDir)
    {
        var srcAssets = Path.Combine(sourceStorageDir, "assets");
        if (!Directory.Exists(srcAssets))
            return 0;

        var dstAssets = Path.Combine(targetWorkspaceDir, "assets");
        int count = 0;
        foreach (var srcFile in Directory.EnumerateFiles(srcAssets, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(srcAssets, srcFile);
            if (!PathConfinement.TryResolveInside(dstAssets, rel, out var dstFile))
                continue;

            var parent = Path.GetDirectoryName(dstFile);
            if (!string.IsNullOrWhiteSpace(parent))
                Directory.CreateDirectory(parent);

            File.Copy(srcFile, dstFile, overwrite: true);
            count++;
        }

        return count;
    }
}
