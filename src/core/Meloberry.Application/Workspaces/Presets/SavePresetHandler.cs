using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Kernel;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Workspaces.Presets;

namespace Meloberry.Application.Workspaces.Presets;

public sealed record SavePresetCommand(
    string? InputFilePath = null,
    string? InlineJson = null,
    string? FromSessionId = null,
    string? WorkspacePath = null,
    string? Name = null,
    string? Description = null);

public sealed class SavePresetHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IPresetRepository presetRepository,
    IContentSpecRegistry contentSpecRegistry,
    GetSessionEditorHandler getSessionEditorHandler)
{
    public async Task<Result<WorkflowPreset>> HandleAsync(SavePresetCommand command, CancellationToken cancellationToken = default)
    {
        bool hasJsonInput = command.InlineJson is not null || !string.IsNullOrWhiteSpace(command.InputFilePath);
        bool hasFromSession = !string.IsNullOrWhiteSpace(command.FromSessionId);

        if (hasJsonInput && hasFromSession)
            return PresetErrors.InvalidInput("Specify either preset JSON/file input or '--from-session <sessionId>', not both.");

        WorkflowPreset candidate;
        if (hasFromSession)
        {
            var editorRes = await getSessionEditorHandler.HandleAsync(
                new GetSessionEditorQuery(command.FromSessionId!.Trim(), command.WorkspacePath),
                cancellationToken);
            if (!editorRes.IsSuccess) return editorRes.Error!;

            var snapshot = editorRes.Value.Session;
            var wfName = !string.IsNullOrWhiteSpace(command.Name) ? command.Name.Trim() : (snapshot.Title ?? string.Empty);
            var wfDesc = !string.IsNullOrWhiteSpace(command.Description) ? command.Description.Trim() : (snapshot.Description ?? string.Empty);
            var presetComps = (snapshot.Components ?? []).Select(ExportPresetHandler.ToPresetComponent).ToList();

            candidate = new WorkflowPreset(
                Id: string.Empty,
                Name: wfName,
                Description: wfDesc,
                Components: presetComps,
                IsBuiltIn: false);
        }
        else
        {
            var rawRes = await JsonInputLoader.ReadInlineOrWorkspaceFileAsync(
                workingDirectoryProvider,
                command.InlineJson,
                command.InputFilePath,
                entityLabel: "Preset",
                missingInputErrorCode: "Preset.InvalidInput",
                missingInputMessage: "Provide a preset JSON file path, '-' for stdin, or '--from-session <sessionId>'.",
                cancellationToken: cancellationToken);
            if (!rawRes.IsSuccess) return rawRes.Error!;

            var presetRes = ExportPresetHandler.ParseInlineExportInput(rawRes.Value, command.Name, command.Description);
            if (!presetRes.IsSuccess) return presetRes.Error!;

            var wrapper = presetRes.Value;
            if (wrapper.Scope != PresetFileScope.Workflow || wrapper.WorkflowPreset is null)
                return PresetErrors.InvalidFile("Expected an '.mbypreset' workflow preset envelope or raw WorkflowPreset JSON.");

            candidate = wrapper.WorkflowPreset;
        }

        var validator = new PresetValidator(contentSpecRegistry);
        var validationRes = validator.ValidateWorkflowPreset(candidate, requireCustomIdProtection: true);
        if (!validationRes.IsSuccess) return validationRes.Error!;

        var normalized = PresetNormalizationHelpers.NormalizeWorkflowPreset(candidate, isBuiltIn: false);
        return await presetRepository.SaveCustomPresetAsync(normalized, explicitTargetFilePath: null, cancellationToken);
    }
}
