using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Drafting.Presets;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Drafting;

public sealed record DraftSpecValidationIssue(
    string ComponentId,
    string SpecId,
    string ErrorCode,
    string Message,
    string? Hint = null,
    string Severity = "Error");

public sealed record DraftValidationErrorData(
    int IssueCount,
    IReadOnlyList<DraftSpecValidationIssue> Issues);

public interface IDraftContentValidator
{
    Task<IReadOnlyList<DraftSpecValidationIssue>> ValidateDraftAsync(
        WorkspaceDraft draft,
        string workspaceDirectory,
        CancellationToken cancellationToken = default,
        bool checkEmptyStructure = false);
}

public interface IDraftRepository
{
    Task<Result<WorkspaceDraft>> LoadOrCreateDefaultAsync(string workspaceDirectory, CancellationToken cancellationToken = default);
    Task SaveAsync(string workspaceDirectory, WorkspaceDraft draft, CancellationToken cancellationToken = default);
}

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
