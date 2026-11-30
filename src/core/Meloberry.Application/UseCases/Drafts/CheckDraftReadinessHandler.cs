using System.Text.Json;
using Meloberry.Application.Abstractions;
using Meloberry.Domain.Common;
using Meloberry.Domain.Drafts;

namespace Meloberry.Application.UseCases.Drafts;

public sealed record CheckDraftReadinessQuery(
    string? WorkspacePath = null,
    string? BlueprintFilePath = null,
    string? InlineBlueprintJson = null);

public sealed class CheckDraftReadinessHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IDraftRepository draftRepository)
{
    public async Task<Result<DraftReadinessReport>> HandleAsync(
        CheckDraftReadinessQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (query.InlineBlueprintJson is not null || !string.IsNullOrWhiteSpace(query.BlueprintFilePath))
        {
            string rawJson;
            if (query.InlineBlueprintJson is not null)
            {
                rawJson = query.InlineBlueprintJson.TrimStart('\uFEFF');
            }
            else
            {
                var path = query.BlueprintFilePath!.Trim();
                if (!workingDirectoryProvider.FileExists(path))
                    return new Error("Json.FileNotFound", $"Blueprint file '{path}' was not found.", ErrorType.NotFound);
                rawJson = (await File.ReadAllTextAsync(path, cancellationToken)).TrimStart('\uFEFF');
            }

            if (string.IsNullOrWhiteSpace(rawJson))
                return new Error("Json.ParseError", "Blueprint JSON payload cannot be empty.", ErrorType.Validation);

            WorkspaceDraftSnapshot? snapshot;
            try
            {
                snapshot = JsonSerializer.Deserialize<WorkspaceDraftSnapshot>(rawJson, DraftValidationHelpers.JsonOptions);
            }
            catch (JsonException ex)
            {
                return new Error("Json.ParseError", $"Invalid blueprint JSON: {ex.Message}", ErrorType.Validation, Path: ex.Path);
            }

            if (snapshot is null)
                return new Error("Json.ParseError", "Blueprint JSON payload cannot be null.", ErrorType.Validation);

            var draftFromBlueprint = WorkspaceDraft.Rehydrate(snapshot, workingDirectoryOverride: query.WorkspacePath);
            return draftFromBlueprint.EvaluateReadiness();
        }

        var wsRes = DraftValidationHelpers.ResolveExistingWorkspace(workingDirectoryProvider, query.WorkspacePath);
        if (!wsRes.IsSuccess) return wsRes.Error!;

        var draft = await draftRepository.LoadOrCreateDefaultAsync(wsRes.Value, cancellationToken);
        return draft.EvaluateReadiness();
    }
}
