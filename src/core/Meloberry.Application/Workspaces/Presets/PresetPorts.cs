using Meloberry.Domain.Kernel;
using Meloberry.Domain.Workspaces.Presets;

namespace Meloberry.Application.Workspaces.Presets;

public interface IPresetRepository
{
    string PresetsDirectory { get; }
    Task<IReadOnlyList<WorkflowPreset>> ListCustomPresetsAsync(CancellationToken cancellationToken = default);
    Task<WorkflowPreset?> FindCustomByIdAsync(string presetId, CancellationToken cancellationToken = default);
    Task<WorkflowPreset> SaveCustomPresetAsync(WorkflowPreset preset, string? explicitTargetFilePath = null, CancellationToken cancellationToken = default);
    Task<bool> DeleteCustomPresetAsync(string presetId, CancellationToken cancellationToken = default);
    Task WritePresetFileAsync(string filePath, MbyPresetFile presetFile, CancellationToken cancellationToken = default);
    Task<Result<MbyPresetFile>> ReadPresetFileAsync(string filePath, CancellationToken cancellationToken = default);
}
