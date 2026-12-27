using Meloberry.Application.AgentBridge;
using Meloberry.Application.Kernel;
using Meloberry.Application.Workspaces;
using Meloberry.Application.Workspaces.Presets;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Workspaces;
using Meloberry.Domain.Workspaces.Presets;

namespace Meloberry.Application.Orchestration;

public sealed record ActivateWorkspaceCommand(
    string? WorkspacePath = null,
    string? SessionId = null,
    string? Title = null,
    bool HasTitle = false,
    string? Description = null,
    bool HasDescription = false,
    bool EnsureDefaultComponent = false,
    bool WriteAgentsMd = true,
    bool PdfRuntimeReady = true,
    string? SourcePackagePath = null,
    string? PresetId = null);

public sealed record ActivateWorkspaceResponse(
    string WorkspacePath,
    SessionEditorSnapshot? Session,
    string? AgentsMdPath,
    bool CliResolved,
    string? CliPath,
    IReadOnlyList<string>? ExportedDocPaths = null);

public sealed class ActivateWorkspaceHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    ExportWorkspaceDocsHandler exportWorkspaceDocsHandler,
    ICliExecutableResolver? cliExecutableResolver = null,
    IPresetRepository? presetRepository = null,
    IWorkspaceRepository? workspaceRepository = null,
    IIdGenerator? idGenerator = null)
{
    public async Task<Result<ActivateWorkspaceResponse>> HandleAsync(
        ActivateWorkspaceCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        string fullWs;
        try
        {
            fullWs = Path.TrimEndingDirectorySeparator(workingDirectoryProvider.NormalizeDirectoryPath(command.WorkspacePath));
            if (string.IsNullOrWhiteSpace(fullWs))
                return SessionAuthoringErrors.InvalidPath(command.WorkspacePath ?? string.Empty, "Workspace path cannot be empty.");
            Directory.CreateDirectory(fullWs);
        }
        catch (Exception ex)
        {
            return SessionAuthoringErrors.InvalidPath(command.WorkspacePath ?? string.Empty, ex.Message);
        }

        SessionDocumentContext? doc = null;
        if (workspaceRepository is not null)
        {
            if (!string.IsNullOrWhiteSpace(command.SessionId))
                doc = await workspaceRepository.LoadSessionDocumentAsync(command.SessionId.Trim(), cancellationToken);
            doc ??= await workspaceRepository.LoadSessionDocumentByDirectoryAsync(fullWs, cancellationToken);

            if (doc is null && (command.HasTitle || command.HasDescription || !string.IsNullOrWhiteSpace(command.PresetId) || command.EnsureDefaultComponent))
            {
                var dirName = Path.GetFileName(fullWs);
                var sessionId = !string.IsNullOrWhiteSpace(command.SessionId)
                    ? command.SessionId.Trim()
                    : (dirName.StartsWith("Session_", StringComparison.Ordinal) ? dirName : (idGenerator?.NewSessionId() ?? $"Session_{Guid.NewGuid():N}"));

                var components = new List<SessionComponent>();
                var pendingSpecs = new List<PendingSpecItem>();

                if (!string.IsNullOrWhiteSpace(command.PresetId))
                {
                    var preset = BuiltInPresetsCatalog.FindById(command.PresetId);
                    if (preset is null && presetRepository is not null)
                        preset = await presetRepository.FindCustomByIdAsync(command.PresetId.Trim(), cancellationToken);
                    if (preset is null)
                        return PresetErrors.NotFound(command.PresetId.Trim());
                    ApplyPresetHandler.BuildPresetComponents(sessionId, fullWs, preset.Components ?? [], components, pendingSpecs);
                }
                else if (command.EnsureDefaultComponent)
                {
                    var art = SessionComponent.CreateArticle("a1", sessionId, 1);
                    art.SetTitle("Article 1");
                    components.Add(art);
                }

                var title = !string.IsNullOrWhiteSpace(command.Title) ? command.Title.Trim() : SessionAuthoringErrors.DefaultTitle;
                var session = StudySession.Rehydrate(sessionId, fullWs, components.FirstOrDefault()?.Id, components, title, command.Description);
                var studioMeta = new SessionStudioMetadata();
                await workspaceRepository.SaveSessionDocumentAsync(session, pendingSpecs, studioMeta, cancellationToken);
                doc = new SessionDocumentContext(session, pendingSpecs, studioMeta, fullWs);
            }
            else if (doc is not null)
            {
                bool dirty = false;
                if ((command.HasTitle || command.Title is not null) && !string.IsNullOrWhiteSpace(command.Title))
                {
                    doc.Session.SetName(command.Title);
                    dirty = true;
                }
                if (command.HasDescription || command.Description is not null)
                {
                    doc.Session.SetDescription(command.Description ?? string.Empty);
                    dirty = true;
                }

                var pending = doc.PendingSpecs.ToList();
                var session = doc.Session;
                if (!string.IsNullOrWhiteSpace(command.PresetId) && session.Components.Count == 0)
                {
                    var preset = BuiltInPresetsCatalog.FindById(command.PresetId);
                    if (preset is null && presetRepository is not null)
                        preset = await presetRepository.FindCustomByIdAsync(command.PresetId.Trim(), cancellationToken);
                    if (preset is null)
                        return PresetErrors.NotFound(command.PresetId.Trim());
                    var comps = new List<SessionComponent>();
                    var newPending = new List<PendingSpecItem>();
                    ApplyPresetHandler.BuildPresetComponents(session.Id, fullWs, preset.Components ?? [], comps, newPending);
                    session = StudySession.Rehydrate(session.Id, fullWs, comps.FirstOrDefault()?.Id, comps, session.Name, session.Description, session.Subject, session.Topic);
                    pending = newPending;
                    dirty = true;
                }
                else if (command.EnsureDefaultComponent && session.Components.Count == 0)
                {
                    var addRes = session.AddComponent("a1", ComponentKind.Article);
                    if (addRes.IsSuccess) addRes.Value.SetTitle("Article 1");
                    dirty = true;
                }

                if (dirty)
                {
                    await workspaceRepository.SaveSessionDocumentAsync(session, pending, doc.StudioMeta, cancellationToken);
                    doc = new SessionDocumentContext(session, pending, doc.StudioMeta, fullWs);
                }
            }
        }

        var agentsMdPath = Path.Combine(fullWs, "AGENTS.md");
        string? writtenAgentsPath = null;
        IReadOnlyList<string>? exportedDocPaths = null;
        bool agentsExists;

        if (command.WriteAgentsMd)
        {
            var extraSections = new List<string>
            {
                BuildLiveCliWorkflowSection(command.PdfRuntimeReady)
            };
            if (!string.IsNullOrWhiteSpace(command.SourcePackagePath))
            {
                extraSections.Add(BuildEditingExistingPackageSection(command.SourcePackagePath.Trim()));
            }

            var primeRes = await exportWorkspaceDocsHandler.HandleAsync(
                new ExportWorkspaceDocsCommand(
                    WorkspacePath: fullWs,
                    OutputFilePath: agentsMdPath,
                    ExtraSections: extraSections,
                    PdfRuntimeReady: command.PdfRuntimeReady,
                    Force: true),
                cancellationToken);

            if (!primeRes.IsSuccess)
                return primeRes.Error!;

            exportedDocPaths = primeRes.Value.ExportedFiles
                .Where(p => !string.Equals(p, "AGENTS.md", StringComparison.OrdinalIgnoreCase))
                .ToList();
            writtenAgentsPath = primeRes.Value.WrittenPath;
            agentsExists = true;
        }
        else
        {
            agentsExists = workingDirectoryProvider.FileExists(agentsMdPath);
        }

        var resolvedCli = cliExecutableResolver?.ResolveCliExecutablePath();
        var snapshot = doc is not null ? SessionDocumentProjector.ProjectSnapshot(doc, agentsExists) : null;

        return new ActivateWorkspaceResponse(
            WorkspacePath: fullWs,
            Session: snapshot,
            AgentsMdPath: writtenAgentsPath,
            CliResolved: !string.IsNullOrWhiteSpace(resolvedCli),
            CliPath: resolvedCli,
            ExportedDocPaths: exportedDocPaths);
    }

    public static string BuildLiveCliWorkflowSection(bool pdfRuntimeReady = true) =>
        AgentsMdRenderer.BuildLiveCliWorkflowSection(pdfRuntimeReady);

    public static string BuildEditingExistingPackageSection(string sourcePackagePath) =>
        AgentsMdRenderer.BuildEditingExistingPackageSection(sourcePackagePath);
}
