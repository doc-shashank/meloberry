using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Kernel;
using Meloberry.Application.Packaging;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Workspaces;

namespace Meloberry.Application.Orchestration;

public sealed record OpenPackageForEditingCommand(
    string PackagePath,
    string? WorkingDirectory = null,
    bool ActivateAgentBridge = false,
    bool PdfRuntimeReady = true,
    bool Force = false);

public sealed record OpenPackageForEditingResponse(
    string WorkspacePath,
    string ImportedWorkspaceId,
    string ImportedKind,
    SessionEditorSnapshot Session,
    int CopiedAssetCount,
    string? SessionJsonPath = null,
    string? AgentsMdPath = null,
    bool CliResolved = false,
    string? CliPath = null);

public sealed class OpenPackageForEditingHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IPackageExporter packageExporter,
    IWorkspaceRepository workspaceRepository,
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
        }
        catch (Exception ex)
        {
            return SessionAuthoringErrors.InvalidPath(command.WorkingDirectory ?? string.Empty, ex.Message);
        }

        if (managedSessionId is null && !command.Force)
        {
            var existingSessionJson = Path.Combine(workDir, "session.json");
            if (workingDirectoryProvider.FileExists(existingSessionJson))
            {
                return new Error(
                    "File.AlreadyExists",
                    $"Target file '{existingSessionJson}' already exists.",
                    ErrorType.Validation,
                    Hint: "Pass '--force' to overwrite existing files.");
            }
        }
        else if (managedSessionId is not null && !command.Force)
        {
            var inspectRes = await packageExporter.InspectPackageAsync(
                fullPkgPath,
                includeCoverThumbnail: false,
                checkConflicts: false,
                destinationDirectory: null,
                cancellationToken: cancellationToken);
            if (!inspectRes.IsSuccess)
                return inspectRes.Error!;

            var inspected = inspectRes.Value;
            if (!string.Equals(inspected.Kind, "course", StringComparison.OrdinalIgnoreCase))
            {
                var sourceSessionId = inspected.Sessions.FirstOrDefault()?.Id ?? inspected.Id;
                if (!string.IsNullOrWhiteSpace(sourceSessionId))
                {
                    var existingEntry = await workspaceRepository.GetCatalogEntryAsync(sourceSessionId, cancellationToken);
                    if (existingEntry is not null)
                    {
                        return new Error(
                            "Package.SessionConflict",
                            $"Session '{sourceSessionId}' from package already exists in the managed library.",
                            ErrorType.Conflict,
                            Hint: "Pass '--force' to open a new managed copy.");
                    }
                }
            }
        }

        var unpackRes = await packageExporter.UnpackPackageAsync(
            fullPkgPath,
            workDir,
            cancellationToken,
            rejectCoursePack: true);
        if (!unpackRes.IsSuccess)
            return unpackRes.Error!;

        var unpacked = unpackRes.Value;
        var targetSessionId = managedSessionId ?? unpacked.Session.Id;
        var targetSession = StudySession.Rehydrate(
            targetSessionId,
            workDir,
            unpacked.Session.ActiveComponentId,
            unpacked.Session.Components,
            unpacked.Session.Name,
            unpacked.Session.Description,
            unpacked.Session.Subject,
            unpacked.Session.Topic);

        string? sessionJsonPath = null;
        if (managedSessionId is not null)
        {
            await workspaceRepository.SaveSessionAsync(targetSession, cancellationToken);
        }
        else
        {
            sessionJsonPath = Path.Combine(workDir, "session.json");
            await File.WriteAllTextAsync(
                sessionJsonPath,
                WorkspaceIrProjector.ProjectSessionToIrJson(targetSession),
                cancellationToken);
        }

        string? agentsMdPath = null;
        bool cliResolved = false;
        string? cliPath = null;
        bool agentsExists = workingDirectoryProvider.FileExists(Path.Combine(workDir, "AGENTS.md"));

        if (command.ActivateAgentBridge && activateWorkspaceHandler is not null)
        {
            var actRes = await activateWorkspaceHandler.HandleAsync(
                new ActivateWorkspaceCommand(
                    WorkspacePath: workDir,
                    SessionId: managedSessionId,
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
            agentsExists = true;
        }

        var finalSnapshot = SessionDocumentProjector.ProjectSnapshot(
            new SessionDocumentContext(targetSession, [], new SessionStudioMetadata(), workDir),
            agentsMdExists: agentsExists);

        return new OpenPackageForEditingResponse(
            WorkspacePath: workDir,
            ImportedWorkspaceId: targetSessionId,
            ImportedKind: "session",
            Session: finalSnapshot,
            CopiedAssetCount: unpacked.ExtractedAssetCount,
            SessionJsonPath: sessionJsonPath,
            AgentsMdPath: agentsMdPath,
            CliResolved: cliResolved,
            CliPath: cliPath);
    }
}
