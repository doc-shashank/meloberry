using Meloberry.Application.Kernel;
using Meloberry.Application.LiveSync;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Drafting.Presets;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Drafting;

public sealed record ApplyPresetCommand(
    string? PresetId = null,
    string? FilePath = null,
    string? WorkspacePath = null,
    string? TargetComponentId = null,
    bool EmitSignal = false,
    string? SignalDirectory = null,
    string? Source = null,
    bool SuppressSignal = false);

public sealed record ApplyPresetResponse(
    string WorkspacePath,
    string PresetName,
    PresetFileScope Scope,
    WorkspaceDraftSnapshot Draft,
    string? SignalPath = null);

public sealed class ApplyPresetHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IDraftRepository draftRepository,
    IPresetRepository presetRepository,
    IBuildSignalWriter? signalWriter = null,
    IWorkspaceEventBus? eventBus = null,
    ISignalPolicy? signalPolicy = null)
{
    public async Task<Result<ApplyPresetResponse>> HandleAsync(ApplyPresetCommand command, CancellationToken cancellationToken = default)
    {
        bool hasId = !string.IsNullOrWhiteSpace(command.PresetId);
        bool hasFile = !string.IsNullOrWhiteSpace(command.FilePath);
        if (hasId == hasFile)
            return PresetErrors.InvalidInput("Specify either a preset ID or '--file <file.mbypreset>', not both.");

        var wsRes = DraftValidationHelpers.ResolveExistingWorkspace(workingDirectoryProvider, command.WorkspacePath);
        if (!wsRes.IsSuccess) return wsRes.Error!;
        var fullWs = wsRes.Value;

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

        var draftRes = await draftRepository.LoadOrCreateDefaultAsync(fullWs, cancellationToken);
        if (!draftRes.IsSuccess) return draftRes.Error!;
        var draft = draftRes.Value;
        var currentSnap = draft.ToSnapshot();

        string summary;
        string? targetCompId = null;

        if (resolvedFile.Scope == PresetFileScope.Component)
        {
            if (resolvedFile.ComponentPreset is null)
                return PresetErrors.InvalidFile("Component preset is missing 'componentPreset'.");
            if (string.IsNullOrWhiteSpace(command.TargetComponentId))
                return PresetErrors.ScopeMismatch("Applying a component preset requires '--comp <componentId>'.");

            var applyCompRes = draft.ApplyComponentBlueprint(command.TargetComponentId, resolvedFile.ComponentPreset);
            if (!applyCompRes.IsSuccess) return applyCompRes.Error!;
            summary = applyCompRes.Value.Summary;
            targetCompId = applyCompRes.Value.TargetComponentId;
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(command.TargetComponentId))
                return PresetErrors.ScopeMismatch("Workflow presets apply to the entire draft and cannot be used with '--comp'.");
            if (resolvedFile.WorkflowPreset is null)
                return PresetErrors.InvalidFile("Workflow preset is missing 'workflowPreset'.");

            var wf = PresetNormalizationHelpers.NormalizeWorkflowPreset(resolvedFile.WorkflowPreset, resolvedFile.WorkflowPreset.IsBuiltIn);
            bool hasDefaultTitle = string.IsNullOrWhiteSpace(currentSnap.Title) ||
                                   string.Equals(currentSnap.Title, WorkspaceDraft.DefaultTitle, StringComparison.Ordinal) ||
                                   string.Equals(currentSnap.Title, BuiltInPresetsCatalog.All[0].Name, StringComparison.Ordinal);

            var replacedSnapshot = currentSnap with
            {
                Title = hasDefaultTitle ? wf.Name : currentSnap.Title,
                Components = wf.Components
            };
            draft = WorkspaceDraft.Rehydrate(replacedSnapshot, workingDirectoryOverride: fullWs);
            summary = $"Applied workflow preset '{wf.Name}'.";
        }

        await draftRepository.SaveAsync(fullWs, draft, cancellationToken);

        var signalPath = await DraftSignalPublisher.PublishAsync(
            signalWriter,
            signalPolicy,
            eventBus,
            fullWs,
            op: "apply-preset",
            summary: summary,
            targetComponentId: targetCompId,
            source: command.Source,
            emitSignal: command.EmitSignal,
            suppressSignal: command.SuppressSignal,
            signalDirectory: command.SignalDirectory,
            cancellationToken: cancellationToken);

        bool agentsExists = workingDirectoryProvider.FileExists(Path.Combine(fullWs, "AGENTS.md"));
        var finalSnap = draft.ToSnapshot(agentsMdExistsOverride: agentsExists) with { WorkingDirectory = fullWs };

        return new ApplyPresetResponse(fullWs, resolvedFile.Name, resolvedFile.Scope, finalSnap, signalPath);
    }
}
