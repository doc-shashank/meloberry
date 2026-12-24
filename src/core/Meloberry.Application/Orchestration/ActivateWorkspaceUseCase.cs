using System.Text;
using Meloberry.Application.AgentBridge;
using Meloberry.Application.Drafting;
using Meloberry.Application.Kernel;
using Meloberry.Application.LiveSync;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Drafting.Presets;
using Meloberry.Domain.Drafting.Scaffolding;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Orchestration;

public sealed record ActivateWorkspaceCommand(
    string? WorkspacePath = null,
    string? Title = null,
    bool HasTitle = false,
    string? Description = null,
    bool HasDescription = false,
    bool EnsureDefaultComponent = false,
    bool EmitSignal = false,
    string? Source = null,
    bool WriteAgentsMd = true,
    bool IncludeMelomgGuidance = true,
    bool MelomgRuntimeReady = true,
    string? SourcePackagePath = null,
    string? PresetId = null);

public sealed record ActivateWorkspaceResponse(
    string WorkspacePath,
    WorkspaceDraftSnapshot Draft,
    string? AgentsMdPath,
    bool CliResolved,
    string? CliPath,
    IReadOnlyList<string>? ExportedDocPaths = null);

public sealed class ActivateWorkspaceHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IDraftRepository draftRepository,
    ExportWorkspaceDocsHandler exportWorkspaceDocsHandler,
    ICliExecutableResolver? cliExecutableResolver = null,
    IBuildSignalWriter? signalWriter = null,
    IWorkspaceEventBus? eventBus = null,
    IPresetRepository? presetRepository = null,
    IWorkspaceRepository? workspaceRepository = null,
    IStoragePathProvider? storagePathProvider = null)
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
                return DraftErrors.InvalidPath(command.WorkspacePath ?? string.Empty, "Workspace path cannot be empty.");
            Directory.CreateDirectory(fullWs);
        }
        catch (Exception ex)
        {
            return DraftErrors.InvalidPath(command.WorkspacePath ?? string.Empty, ex.Message);
        }

        var draftRes = await draftRepository.LoadOrCreateDefaultAsync(fullWs, cancellationToken);
        if (!draftRes.IsSuccess) return draftRes.Error!;
        var draft = draftRes.Value;

        bool updateTitle = command.HasTitle || command.Title is not null;
        bool updateDescription = command.HasDescription || command.Description is not null;
        if (updateTitle || updateDescription)
        {
            var patchRes = draft.PatchMetadata(
                title: command.Title,
                hasTitle: updateTitle,
                description: command.Description,
                hasDescription: updateDescription,
                workflowMode: null,
                useMelomgForPdfs: null,
                allowPlaceholdersOnFinalize: null,
                sourceText: null,
                hasSourceText: false);
            if (!patchRes.IsSuccess)
                return patchRes.Error!;
        }

        if (!string.IsNullOrWhiteSpace(command.PresetId))
        {
            var preset = BuiltInPresetsCatalog.FindById(command.PresetId);
            if (preset is null && presetRepository is not null)
                preset = await presetRepository.FindCustomByIdAsync(command.PresetId.Trim(), cancellationToken);

            if (preset is null)
                return PresetErrors.NotFound(command.PresetId.Trim());

            if (draft.Components.Count == 0)
            {
                IReadOnlyList<BlueprintComponent> presetComponents = preset.Components is { Count: > 0 }
                    ? preset.Components.ToList()
                    : [];

                var updatedSnap = draft.ToSnapshot() with
                {
                    Components = presetComponents,
                    WorkingDirectory = fullWs
                };
                draft = WorkspaceDraft.Rehydrate(updatedSnap, workingDirectoryOverride: fullWs);
            }
        }
        else if (command.EnsureDefaultComponent && draft.Components.Count == 0)
        {
            var addRes = draft.AddComponent(BlueprintComponentKind.Article, "Article 1");
            if (!addRes.IsSuccess)
                return addRes.Error!;
        }

        await draftRepository.SaveAsync(fullWs, draft, cancellationToken);

        if (workspaceRepository is not null && storagePathProvider is not null)
        {
            var dirName = Path.GetFileName(fullWs.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var sessionsRoot = Path.GetFullPath(storagePathProvider.SessionsDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (dirName.StartsWith("Session_", StringComparison.Ordinal) &&
                fullWs.StartsWith(sessionsRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                int articleCount = draft.Components.Count(c => c.Kind == BlueprintComponentKind.Article);
                int questionCount = draft.Components.Where(c => c.Kind == BlueprintComponentKind.Quiz).Sum(c => c.OrderedItems?.Count ?? 0);
                await workspaceRepository.UpsertDraftSessionCatalogAsync(
                    dirName,
                    draft.Title,
                    draft.Description,
                    fullWs,
                    articleCount,
                    questionCount,
                    cancellationToken);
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
                BuildLiveCliWorkflowSection(command.IncludeMelomgGuidance, command.MelomgRuntimeReady)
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
                    IncludeMelomgGuidance: command.IncludeMelomgGuidance,
                    MelomgRuntimeReady: command.MelomgRuntimeReady),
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

        if (command.EmitSignal)
        {
            await DraftSignalPublisher.PublishAsync(
                signalWriter,
                signalPolicy: null,
                eventBus,
                fullWs,
                op: "activate",
                summary: "Activated workspace (session).",
                source: command.Source,
                emitSignal: true,
                suppressSignal: false,
                signalDirectory: fullWs,
                cancellationToken: cancellationToken);
        }

        var snapshot = draft.ToSnapshot(agentsMdExistsOverride: agentsExists) with { WorkingDirectory = fullWs };
        return new ActivateWorkspaceResponse(
            WorkspacePath: fullWs,
            Draft: snapshot,
            AgentsMdPath: writtenAgentsPath,
            CliResolved: !string.IsNullOrWhiteSpace(resolvedCli),
            CliPath: resolvedCli,
            ExportedDocPaths: exportedDocPaths);
    }

    public static string BuildLiveCliWorkflowSection(
        bool includeMelomg = true,
        bool melomgRuntimeReady = true) =>
        AgentsMdRenderer.BuildLiveCliWorkflowSection(includeMelomg, melomgRuntimeReady);

    public static string BuildEditingExistingPackageSection(string sourcePackagePath) =>
        AgentsMdRenderer.BuildEditingExistingPackageSection(sourcePackagePath);
}
