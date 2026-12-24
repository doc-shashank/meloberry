using Meloberry.Application.Kernel;
using Meloberry.Domain.Drafting.Presets;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Drafting;

public sealed record ImportPresetCommand(string FilePath);

public sealed class ImportPresetHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IPresetRepository presetRepository)
{
    public async Task<Result<WorkflowPreset>> HandleAsync(ImportPresetCommand command, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(command.FilePath))
            return PresetErrors.InvalidInput("Preset file path is required.");

        if (!workingDirectoryProvider.FileExists(command.FilePath))
            return PresetErrors.NotFound(command.FilePath);

        var readRes = await presetRepository.ReadPresetFileAsync(command.FilePath, cancellationToken);
        if (!readRes.IsSuccess) return readRes.Error!;

        var file = readRes.Value;
        if (file.Scope != PresetFileScope.Workflow || file.WorkflowPreset is null)
            return PresetErrors.InvalidFile("Only workflow '.mbypreset' files can be imported into the workflow preset library.");

        var candidate = file.WorkflowPreset with
        {
            Id = BuiltInPresetsCatalog.IsBuiltInId(file.WorkflowPreset.Id) ? string.Empty : file.WorkflowPreset.Id,
            Name = string.IsNullOrWhiteSpace(file.WorkflowPreset.Name) ? file.Name : file.WorkflowPreset.Name,
            Description = string.IsNullOrWhiteSpace(file.WorkflowPreset.Description) ? (file.Description ?? string.Empty) : file.WorkflowPreset.Description
        };

        var normalized = PresetNormalizationHelpers.NormalizeWorkflowPreset(candidate, isBuiltIn: false, stripContent: true);
        return await presetRepository.SaveCustomPresetAsync(normalized, explicitTargetFilePath: null, cancellationToken);
    }
}
