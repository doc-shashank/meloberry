using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Kernel;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Workspaces;
using Meloberry.Domain.Workspaces.Presets;

namespace Meloberry.Application.Workspaces.Presets;

public sealed record ApplyPresetCommand(
    string? PresetId = null,
    string? FilePath = null,
    string? SessionId = null,
    string? WorkspacePath = null,
    string? TargetComponentId = null);

public sealed record ApplyPresetResponse(
    string SessionId,
    string WorkspacePath,
    string PresetName,
    PresetFileScope Scope,
    SessionEditorSnapshot Session);

public sealed class ApplyPresetHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IWorkspaceRepository workspaceRepository,
    ManagedSessionResolver sessionResolver,
    IPresetRepository presetRepository)
{
    public async Task<Result<ApplyPresetResponse>> HandleAsync(ApplyPresetCommand command, CancellationToken cancellationToken = default)
    {
        bool hasId = !string.IsNullOrWhiteSpace(command.PresetId);
        bool hasFile = !string.IsNullOrWhiteSpace(command.FilePath);
        if (hasId == hasFile)
            return PresetErrors.InvalidInput("Specify either a preset ID or '--file <file.mbypreset>', not both.");

        var docRes = await SessionDocumentResolver.ResolveAsync(
            workspaceRepository, workingDirectoryProvider, sessionResolver,
            command.SessionId, command.WorkspacePath, cancellationToken);
        if (!docRes.IsSuccess) return docRes.Error!;
        var doc = docRes.Value;

        MbyPresetFile resolvedFile;
        if (hasFile)
        {
            var fileRes = await presetRepository.ReadPresetFileAsync(command.FilePath!.Trim(), cancellationToken);
            if (!fileRes.IsSuccess) return fileRes.Error!;
            resolvedFile = fileRes.Value;
        }
        else
        {
            var presetId = command.PresetId!.Trim();
            var builtIn = BuiltInPresetsCatalog.FindById(presetId);
            var wf = builtIn ?? await presetRepository.FindCustomByIdAsync(presetId, cancellationToken);
            if (wf is null)
                return PresetErrors.NotFound(presetId);

            resolvedFile = new MbyPresetFile(0, PresetFileScope.Workflow, wf.Name, wf.Description, wf, null);
        }

        var session = doc.Session;
        var pendingList = doc.PendingSpecs.ToList();

        if (resolvedFile.Scope == PresetFileScope.Component)
        {
            if (resolvedFile.ComponentPreset is null)
                return PresetErrors.InvalidFile("Component preset is missing 'componentPreset'.");
            if (string.IsNullOrWhiteSpace(command.TargetComponentId))
                return PresetErrors.ScopeMismatch("Applying a component preset requires '--comp <componentId>'.");

            var comp = session.Components.FirstOrDefault(c => string.Equals(c.Id, command.TargetComponentId.Trim(), StringComparison.OrdinalIgnoreCase));
            if (comp is null)
                return SessionAuthoringErrors.ComponentNotFound(command.TargetComponentId);
            if (comp.Kind != resolvedFile.ComponentPreset.Kind)
                return PresetErrors.ComponentKindMismatch(comp.Id, comp.Kind, resolvedFile.ComponentPreset.Kind);

            // Replace items in target component with preset pending specs
            foreach (var b in comp.ArticleBlocks.ToList()) comp.DeleteBlock(b.Id);
            if (comp.Quiz is not null)
                foreach (var q in comp.Quiz.Questions.ToList()) comp.Quiz.DeleteQuestion(q.Id);
            if (comp.SupportsArticleBlocks) comp.SetLinkCards([]);
            pendingList.RemoveAll(p => string.Equals(p.ComponentId, comp.Id, StringComparison.OrdinalIgnoreCase));

            int idx = 1;
            foreach (var item in resolvedFile.ComponentPreset.OrderedItems ?? [])
            {
                pendingList.Add(PendingSpecItem.Create(
                    id: item.Id,
                    componentId: comp.Id,
                    sortIndex: idx++,
                    topic: item.Topic,
                    subtype: item.Subtype,
                    contentMode: SpecContentMode.None,
                    notes: item.Notes,
                    stageIndex: item.StageIndex));
            }
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(command.TargetComponentId))
                return PresetErrors.ScopeMismatch("Workflow presets apply to the entire session and cannot be used with '--comp'.");
            if (resolvedFile.WorkflowPreset is null)
                return PresetErrors.InvalidFile("Workflow preset is missing 'workflowPreset'.");

            var wf = PresetNormalizationHelpers.NormalizeWorkflowPreset(resolvedFile.WorkflowPreset, resolvedFile.WorkflowPreset.IsBuiltIn);
            bool hasDefaultTitle = string.IsNullOrWhiteSpace(session.Name) ||
                                   string.Equals(session.Name, session.Id, StringComparison.Ordinal) ||
                                   string.Equals(session.Name, SessionAuthoringErrors.DefaultTitle, StringComparison.Ordinal) ||
                                   string.Equals(session.Name, BuiltInPresetsCatalog.All[0].Name, StringComparison.Ordinal);

            var nextTitle = hasDefaultTitle ? wf.Name : session.Name;
            var newComponents = new List<SessionComponent>();
            var newPending = new List<PendingSpecItem>();

            BuildPresetComponents(session.Id, doc.StorageDirectory, wf.Components ?? [], newComponents, newPending);
            session = StudySession.Rehydrate(
                session.Id,
                doc.StorageDirectory,
                newComponents.FirstOrDefault()?.Id,
                newComponents,
                nextTitle,
                session.Description,
                session.Subject,
                session.Topic);
            pendingList = newPending;
        }

        await workspaceRepository.SaveSessionDocumentAsync(session, pendingList, doc.StudioMeta, cancellationToken);

        bool agentsExists = workingDirectoryProvider.FileExists(Path.Combine(doc.StorageDirectory, "AGENTS.md"));
        var finalSnap = SessionDocumentProjector.ProjectSnapshot(
            new SessionDocumentContext(session, pendingList, doc.StudioMeta, doc.StorageDirectory),
            agentsExists);

        return new ApplyPresetResponse(session.Id, doc.StorageDirectory, resolvedFile.Name, resolvedFile.Scope, finalSnap);
    }

    public static void BuildPresetComponents(
        string sessionId,
        string storageDirectory,
        IReadOnlyList<PresetComponent> presetComponents,
        List<SessionComponent> outComponents,
        List<PendingSpecItem> outPending)
    {
        var usedCompIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int cIdx = 0; cIdx < presetComponents.Count; cIdx++)
        {
            var pc = presetComponents[cIdx];
            var compId = string.IsNullOrWhiteSpace(pc.Id) ? $"c{cIdx + 1}" : pc.Id.Trim();
            while (!usedCompIds.Add(compId))
                compId = $"{compId}_{cIdx + 1}";

            Quiz? quiz = pc.Kind is ComponentKind.Quiz or ComponentKind.CaseStudy
                ? Quiz.CreateForComponent(compId, QuizType.Mixed, storageDirectory)
                : null;

            outComponents.Add(SessionComponent.Rehydrate(
                compId,
                sessionId,
                cIdx + 1,
                pc.Kind,
                quiz,
                articleBlocks: [],
                layoutOverrides: null,
                title: pc.Title));

            var usedSpecIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var items = pc.OrderedItems ?? [];
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                var specId = string.IsNullOrWhiteSpace(item.Id) ? $"{item.Topic}_{i + 1}" : item.Id.Trim();
                while (!usedSpecIds.Add(specId))
                    specId = $"{specId}_{i + 1}";

                outPending.Add(PendingSpecItem.Create(
                    id: specId,
                    componentId: compId,
                    sortIndex: i + 1,
                    topic: item.Topic,
                    subtype: item.Subtype,
                    contentMode: SpecContentMode.None,
                    notes: item.Notes,
                    stageIndex: item.StageIndex));
            }
        }
    }
}
