using Meloberry.Application.Kernel;
using Meloberry.Domain.Drafting.Presets;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Drafting;

public sealed record SavePresetCommand(string? InputFilePath = null, string? InlineJson = null);

public sealed class SavePresetHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IPresetRepository presetRepository)
{
    public async Task<Result<WorkflowPreset>> HandleAsync(SavePresetCommand command, CancellationToken cancellationToken = default)
    {
        var rawRes = await JsonInputLoader.ReadInlineOrWorkspaceFileAsync(
            workingDirectoryProvider,
            command.InlineJson,
            command.InputFilePath,
            entityLabel: "Preset",
            missingInputErrorCode: "Preset.InvalidInput",
            missingInputMessage: "Provide a preset JSON file path or '-' for stdin.",
            cancellationToken: cancellationToken);
        if (!rawRes.IsSuccess) return rawRes.Error!;

        var wrapperRes = JsonInputLoader.Deserialize<MbyPresetFile>(
            rawRes.Value,
            DraftValidationHelpers.JsonOptions,
            entityLabel: "Preset",
            emptyErrorCode: "Preset.InvalidFile",
            nullErrorCode: "Preset.InvalidFile");
        if (!wrapperRes.IsSuccess) return wrapperRes.Error!;

        var wrapper = wrapperRes.Value;
        if (wrapper.FormatVersion != 0)
            return PresetErrors.InvalidFile($"Unsupported formatVersion '{wrapper.FormatVersion}'. Expected 0.");
        if (wrapper.Scope != PresetFileScope.Workflow || wrapper.WorkflowPreset is null)
            return PresetErrors.InvalidFile("Expected an '.mbypreset' workflow preset envelope with 'scope: \"workflow\"' and 'workflowPreset'.");

        var parsed = wrapper.WorkflowPreset;
        if (string.IsNullOrWhiteSpace(parsed.Name))
            return PresetErrors.InvalidInput("Preset requires a non-empty 'name'.");

        if (BuiltInPresetsCatalog.IsBuiltInId(parsed.Id))
            return PresetErrors.BuiltInProtected(parsed.Id);

        var normalized = PresetNormalizationHelpers.NormalizeWorkflowPreset(parsed, isBuiltIn: false, stripContent: true);
        return await presetRepository.SaveCustomPresetAsync(normalized, explicitTargetFilePath: null, cancellationToken);
    }
}
