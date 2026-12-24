using Meloberry.Application.Kernel;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Drafting.Presets;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Drafting;

public sealed record ExportPresetCommand(
    string OutputFilePath,
    string? WorkspacePath = null,
    string? ComponentId = null,
    string? InputFilePath = null,
    string? InlineJson = null,
    string? Name = null,
    string? Description = null,
    bool SaveToLibrary = false);

public sealed record ExportPresetResponse(
    string SavedPath,
    PresetFileScope Scope,
    string Name,
    WorkflowPreset? Preset = null);

public sealed class ExportPresetHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IDraftRepository draftRepository,
    IPresetRepository presetRepository)
{
    public async Task<Result<ExportPresetResponse>> HandleAsync(ExportPresetCommand command, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(command.OutputFilePath))
            return PresetErrors.InvalidInput("Output file path (-o / --out) is required for 'preset export'.");

        var outPath = Path.GetFullPath(command.OutputFilePath.Trim());
        if (!outPath.EndsWith(".mbypreset", StringComparison.OrdinalIgnoreCase))
            outPath += ".mbypreset";

        MbyPresetFile presetFile;
        WorkflowPreset? savedWorkflowPreset = null;

        if (command.InlineJson is not null || !string.IsNullOrWhiteSpace(command.InputFilePath))
        {
            var rawRes = await JsonInputLoader.ReadInlineOrWorkspaceFileAsync(
                workingDirectoryProvider,
                command.InlineJson,
                command.InputFilePath,
                entityLabel: "Input preset",
                missingInputErrorCode: "Preset.InvalidInput",
                missingInputMessage: "Provide an input preset file path or inline JSON.",
                cancellationToken: cancellationToken);
            if (!rawRes.IsSuccess) return rawRes.Error!;

            var parseRes = ParseInlineExportInput(rawRes.Value, command.Name, command.Description);
            if (!parseRes.IsSuccess) return parseRes.Error!;
            presetFile = parseRes.Value;
        }
        else
        {
            var wsRes = DraftValidationHelpers.ResolveExistingWorkspace(workingDirectoryProvider, command.WorkspacePath);
            if (!wsRes.IsSuccess) return wsRes.Error!;

            var draftRes = await draftRepository.LoadOrCreateDefaultAsync(wsRes.Value, cancellationToken);
            if (!draftRes.IsSuccess) return draftRes.Error!;

            var snapshot = draftRes.Value.ToSnapshot();

            if (!string.IsNullOrWhiteSpace(command.ComponentId))
            {
                var comp = (snapshot.Components ?? [])
                    .FirstOrDefault(c => string.Equals(c.Id, command.ComponentId.Trim(), StringComparison.OrdinalIgnoreCase));
                if (comp is null)
                    return DraftErrors.ComponentNotFound(command.ComponentId);

                var compName = !string.IsNullOrWhiteSpace(command.Name) ? command.Name.Trim() : comp.Title;
                var strippedComp = PresetNormalizationHelpers.StripContent(PresetNormalizationHelpers.NormalizeComponent(comp));
                presetFile = new MbyPresetFile(
                    FormatVersion: 0,
                    Scope: PresetFileScope.Component,
                    Name: compName,
                    Description: string.IsNullOrWhiteSpace(command.Description) ? null : command.Description.Trim(),
                    WorkflowPreset: null,
                    ComponentPreset: strippedComp);
            }
            else
            {
                var wfName = !string.IsNullOrWhiteSpace(command.Name) ? command.Name.Trim() : (snapshot.Title ?? "Custom Preset");
                var wfDesc = !string.IsNullOrWhiteSpace(command.Description) ? command.Description.Trim() : (snapshot.Description ?? string.Empty);

                var wfPreset = PresetNormalizationHelpers.NormalizeWorkflowPreset(
                    new WorkflowPreset(string.Empty, wfName, wfDesc, snapshot.Components, false),
                    isBuiltIn: false,
                    stripContent: true);

                presetFile = new MbyPresetFile(
                    FormatVersion: 0,
                    Scope: PresetFileScope.Workflow,
                    Name: wfPreset.Name,
                    Description: string.IsNullOrWhiteSpace(wfPreset.Description) ? null : wfPreset.Description,
                    WorkflowPreset: wfPreset,
                    ComponentPreset: null);
            }
        }

        if (command.SaveToLibrary && presetFile.Scope == PresetFileScope.Workflow && presetFile.WorkflowPreset is not null)
        {
            if (BuiltInPresetsCatalog.IsBuiltInId(presetFile.WorkflowPreset.Id))
                return PresetErrors.BuiltInProtected(presetFile.WorkflowPreset.Id);

            var normalizedWf = PresetNormalizationHelpers.NormalizeWorkflowPreset(presetFile.WorkflowPreset, isBuiltIn: false, stripContent: true);
            presetFile = presetFile with { WorkflowPreset = normalizedWf, Name = normalizedWf.Name };

            if (PresetNormalizationHelpers.IsSameDirectory(outPath, presetRepository.PresetsDirectory))
            {
                savedWorkflowPreset = await presetRepository.SaveCustomPresetAsync(normalizedWf, explicitTargetFilePath: outPath, cancellationToken);
            }
            else
            {
                await presetRepository.WritePresetFileAsync(outPath, presetFile, cancellationToken);
                savedWorkflowPreset = await presetRepository.SaveCustomPresetAsync(normalizedWf, explicitTargetFilePath: null, cancellationToken);
            }
        }
        else
        {
            await presetRepository.WritePresetFileAsync(outPath, presetFile, cancellationToken);
            if (presetFile.Scope == PresetFileScope.Workflow)
                savedWorkflowPreset = presetFile.WorkflowPreset;
        }

        return new ExportPresetResponse(outPath, presetFile.Scope, presetFile.Name, savedWorkflowPreset);
    }

    private static Result<MbyPresetFile> ParseInlineExportInput(string rawJson, string? nameOverride, string? descOverride)
    {
        var fileRes = JsonInputLoader.Deserialize<MbyPresetFile>(
            rawJson,
            DraftValidationHelpers.JsonOptions,
            entityLabel: "Preset input",
            emptyErrorCode: "Preset.InvalidFile",
            nullErrorCode: "Preset.InvalidFile");
        if (!fileRes.IsSuccess) return fileRes.Error!;

        var file = fileRes.Value;
        if (file.FormatVersion != 0)
            return PresetErrors.InvalidFile($"Unsupported formatVersion '{file.FormatVersion}'. Expected 0.");

        var name = !string.IsNullOrWhiteSpace(nameOverride) ? nameOverride.Trim() : file.Name;
        if (string.IsNullOrWhiteSpace(name))
            return PresetErrors.InvalidFile("Preset requires a non-empty 'name'.");

        var desc = !string.IsNullOrWhiteSpace(descOverride) ? descOverride.Trim() : file.Description;

        if (file.Scope == PresetFileScope.Component)
        {
            if (file.ComponentPreset is null)
                return PresetErrors.InvalidFile("Component preset requires 'componentPreset'.");
            var strippedComp = PresetNormalizationHelpers.StripContent(PresetNormalizationHelpers.NormalizeComponent(file.ComponentPreset));
            return new MbyPresetFile(0, PresetFileScope.Component, name, desc, null, strippedComp);
        }

        if (file.WorkflowPreset is null)
            return PresetErrors.InvalidFile("Workflow preset requires 'workflowPreset'.");

        var wf = PresetNormalizationHelpers.NormalizeWorkflowPreset(
            file.WorkflowPreset with { Name = name, Description = desc ?? file.WorkflowPreset.Description },
            isBuiltIn: false,
            stripContent: true);
        return new MbyPresetFile(0, PresetFileScope.Workflow, wf.Name, string.IsNullOrWhiteSpace(wf.Description) ? null : wf.Description, wf, null);
    }
}
