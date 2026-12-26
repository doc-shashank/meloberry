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
    bool PdfRuntimeReady = true);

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

        var inspectRes = await packageExporter.InspectPackageAsync(
            fullPkgPath,
            includeCoverThumbnail: false,
            checkConflicts: false,
            destinationDirectory: null,
            cancellationToken);
        if (!inspectRes.IsSuccess)
            return inspectRes.Error!;
        if (!inspectRes.Value.IntegrityVerified)
        {
            return new Error(
                "Package.IntegrityFailed",
                inspectRes.Value.IntegrityError ?? "Package SHA-256 integrity verification failed.",
                ErrorType.Validation);
        }
        if (string.Equals(inspectRes.Value.Kind, "course", StringComparison.OrdinalIgnoreCase))
        {
            return new Error(
                "Package.CoursePackUnsupportedForSingleEdit",
                $"Course pack '{inspectRes.Value.Id}' contains {inspectRes.Value.Sessions.Count} session(s) and cannot be opened as a single editable draft workspace.",
                ErrorType.Validation,
                Hint: "Import the course pack via 'mby pkg import <file.mbypkg>' and open individual sessions for editing.");
        }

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

        var unpackRes = await packageExporter.UnpackPackageAsync(fullPkgPath, workDir, cancellationToken);
        if (!unpackRes.IsSuccess)
            return unpackRes.Error!;

        var unpacked = unpackRes.Value;
        var projectedDraft = WorkspaceToDraftProjector.ProjectSession(unpacked.Session, workDir);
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
                    WriteAgentsMd: true,
                    PdfRuntimeReady: command.PdfRuntimeReady,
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
            ImportedWorkspaceId: unpacked.Session.Id,
            ImportedKind: "session",
            Draft: finalSnapshot,
            CopiedAssetCount: unpacked.ExtractedAssetCount,
            AgentsMdPath: agentsMdPath,
            CliResolved: cliResolved,
            CliPath: cliPath);
    }
}
