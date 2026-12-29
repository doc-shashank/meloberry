using System.Text.Json;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Kernel;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Workspaces;
using Meloberry.Domain.Workspaces.Presets;

namespace Meloberry.Application.Workspaces.Presets;

public sealed record ExportPresetCommand(
    string OutputFilePath,
    string? SessionId = null,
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
    GetSessionEditorHandler getSessionEditorHandler,
    IPresetRepository presetRepository,
    IContentSpecRegistry contentSpecRegistry)
{
    public async Task<Result<ExportPresetResponse>> HandleAsync(ExportPresetCommand command, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(command.OutputFilePath))
            return PresetErrors.InvalidInput("Output file path (-o / --out) is required for 'preset export'.");

        var rawOutPath = Path.GetFullPath(command.OutputFilePath.Trim());
        if (Directory.Exists(rawOutPath))
            return PresetErrors.InvalidInput($"Expected a file path for '-o / --out', but '{command.OutputFilePath}' is a directory.");

        var outPath = rawOutPath.EndsWith(".mbypreset", StringComparison.OrdinalIgnoreCase)
            ? rawOutPath
            : rawOutPath + ".mbypreset";
        if (Directory.Exists(outPath))
            return PresetErrors.InvalidInput($"Expected a file path for '-o / --out', but '{outPath}' is a directory.");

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
            var editorRes = await getSessionEditorHandler.HandleAsync(
                new GetSessionEditorQuery(command.SessionId, command.WorkspacePath),
                cancellationToken);
            if (!editorRes.IsSuccess) return editorRes.Error!;

            var snapshot = editorRes.Value.Session;

            if (!string.IsNullOrWhiteSpace(command.ComponentId))
            {
                var comp = (snapshot.Components ?? [])
                    .FirstOrDefault(c => string.Equals(c.Id, command.ComponentId.Trim(), StringComparison.OrdinalIgnoreCase));
                if (comp is null)
                    return SessionAuthoringErrors.ComponentNotFound(command.ComponentId);

                var compName = !string.IsNullOrWhiteSpace(command.Name) ? command.Name.Trim() : comp.Title;
                var presetComp = ToPresetComponent(comp);
                presetFile = new MbyPresetFile(
                    FormatVersion: 0,
                    Scope: PresetFileScope.Component,
                    Name: compName,
                    Description: string.IsNullOrWhiteSpace(command.Description) ? null : command.Description.Trim(),
                    WorkflowPreset: null,
                    ComponentPreset: presetComp);
            }
            else
            {
                var wfName = !string.IsNullOrWhiteSpace(command.Name) ? command.Name.Trim() : (snapshot.Title ?? "Custom Preset");
                var wfDesc = !string.IsNullOrWhiteSpace(command.Description) ? command.Description.Trim() : (snapshot.Description ?? string.Empty);
                var presetComps = (snapshot.Components ?? []).Select(ToPresetComponent).ToList();

                var wfPreset = PresetNormalizationHelpers.NormalizeWorkflowPreset(
                    new WorkflowPreset(string.Empty, wfName, wfDesc, presetComps, false),
                    isBuiltIn: false);

                presetFile = new MbyPresetFile(
                    FormatVersion: 0,
                    Scope: PresetFileScope.Workflow,
                    Name: wfPreset.Name,
                    Description: string.IsNullOrWhiteSpace(wfPreset.Description) ? null : wfPreset.Description,
                    WorkflowPreset: wfPreset,
                    ComponentPreset: null);
            }
        }

        var validator = new PresetValidator(contentSpecRegistry);
        var validationRes = validator.ValidatePresetFile(presetFile, requireCustomIdProtection: command.SaveToLibrary);
        if (!validationRes.IsSuccess) return validationRes.Error!;

        if (command.SaveToLibrary && presetFile.Scope == PresetFileScope.Workflow && presetFile.WorkflowPreset is not null)
        {
            var normalizedWf = PresetNormalizationHelpers.NormalizeWorkflowPreset(presetFile.WorkflowPreset, isBuiltIn: false);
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

    internal static PresetComponent ToPresetComponent(SessionEditorComponent comp) =>
        new(
            comp.Id,
            comp.Kind,
            comp.Title,
            (comp.OrderedItems ?? [])
                .Select(i => new PresetSpecItem(i.Id, i.Topic, i.InstanceNumber, i.Subtype, i.Notes, i.StageIndex))
                .ToList());

    internal static Result<MbyPresetFile> ParseInlineExportInput(string rawJson, string? nameOverride, string? descOverride)
    {
        if (string.IsNullOrWhiteSpace(rawJson))
            return PresetErrors.InvalidFile("Preset JSON input is empty.");

        bool looksLikeEnvelope;
        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return PresetErrors.InvalidFile("Preset JSON must be a JSON object.");

            var root = doc.RootElement;
            looksLikeEnvelope = root.TryGetProperty("workflowPreset", out _) ||
                                root.TryGetProperty("componentPreset", out _) ||
                                root.TryGetProperty("scope", out _) ||
                                root.TryGetProperty("formatVersion", out _);
        }
        catch (JsonException ex)
        {
            return new Error("Json.ParseError", $"Invalid preset JSON: {ex.Message}", ErrorType.Validation);
        }

        if (!looksLikeEnvelope)
        {
            var rawWfRes = JsonInputLoader.Deserialize<WorkflowPreset>(
                rawJson,
                MeloberryJsonOptions.StrictCamelCase,
                entityLabel: "Workflow preset",
                emptyErrorCode: "Preset.InvalidFile",
                nullErrorCode: "Preset.InvalidFile");
            if (!rawWfRes.IsSuccess) return rawWfRes.Error!;

            var rawWf = rawWfRes.Value;
            var rawName = !string.IsNullOrWhiteSpace(nameOverride) ? nameOverride.Trim() : rawWf.Name;
            if (string.IsNullOrWhiteSpace(rawName))
                return PresetErrors.InvalidFile("Preset requires a non-empty 'name'.");

            var rawDesc = !string.IsNullOrWhiteSpace(descOverride) ? descOverride.Trim() : rawWf.Description;
            var normalizedRawWf = PresetNormalizationHelpers.NormalizeWorkflowPreset(
                rawWf with { Name = rawName, Description = rawDesc ?? string.Empty },
                isBuiltIn: false);
            return new MbyPresetFile(
                FormatVersion: 0,
                Scope: PresetFileScope.Workflow,
                Name: normalizedRawWf.Name,
                Description: string.IsNullOrWhiteSpace(normalizedRawWf.Description) ? null : normalizedRawWf.Description,
                WorkflowPreset: normalizedRawWf,
                ComponentPreset: null);
        }

        var fileRes = JsonInputLoader.Deserialize<MbyPresetFile>(
            rawJson,
            MeloberryJsonOptions.StrictCamelCase,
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
            var normalizedComp = PresetNormalizationHelpers.NormalizeComponent(file.ComponentPreset);
            return new MbyPresetFile(0, PresetFileScope.Component, name, desc, null, normalizedComp);
        }

        if (file.WorkflowPreset is null)
            return PresetErrors.InvalidFile("Workflow preset requires 'workflowPreset'.");

        var wf = PresetNormalizationHelpers.NormalizeWorkflowPreset(
            file.WorkflowPreset with { Name = name, Description = desc ?? file.WorkflowPreset.Description },
            isBuiltIn: false);
        return new MbyPresetFile(0, PresetFileScope.Workflow, wf.Name, string.IsNullOrWhiteSpace(wf.Description) ? null : wf.Description, wf, null);
    }
}
