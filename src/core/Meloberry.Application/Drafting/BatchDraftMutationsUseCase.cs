using System.Text.Json;
using Meloberry.Application.Kernel;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Drafting.Scaffolding;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Drafting;

public sealed record DraftBatchStep(
    string Op,
    string? Title = null,
    bool HasTitle = false,
    string? Description = null,
    bool HasDescription = false,
    DraftWorkflowMode? WorkflowMode = null,
    bool? UsePdfExtraction = null,
    bool? AllowPlaceholdersOnFinalize = null,
    string? SourceText = null,
    bool HasSourceText = false,
    string? Kind = null,
    string? ComponentId = null,
    string? TargetComponentId = null,
    string? SpecId = null,
    string? Topic = null,
    int Quantity = 1,
    string? Subtype = null,
    bool HasSubtype = false,
    IReadOnlyList<string>? Modes = null,
    bool HasModes = false,
    string? Notes = null,
    bool HasNotes = false,
    int? Index = null,
    JsonElement? Data = null,
    string? BodyFile = null,
    bool ClearContent = false,
    WorkspaceDraftSnapshot? ReplacementDraft = null);

public sealed record BatchDraftMutationsCommand(
    string? WorkspacePath,
    IReadOnlyList<DraftBatchStep> Steps,
    bool ValidateContent = true);

public sealed record BatchDraftStepResult(
    int StepIndex,
    string Op,
    string Summary,
    string? TargetComponentId,
    string? TargetSpecId);

public sealed record BatchDraftMutationsResponse(
    string WorkspacePath,
    int StepsApplied,
    IReadOnlyList<BatchDraftStepResult> Results,
    DraftReadinessReport Readiness);

public sealed class BatchDraftMutationsHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IDraftRepository draftRepository,
    IDraftContentValidator contentValidator)
{
    public async Task<Result<BatchDraftMutationsResponse>> HandleAsync(
        BatchDraftMutationsCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (command.Steps is null || command.Steps.Count == 0)
            return new Error("Draft.EmptyBatch", "Batch plan must contain at least one step.", ErrorType.Validation);

        var wsRes = DraftValidationHelpers.ResolveExistingWorkspace(workingDirectoryProvider, command.WorkspacePath);
        if (!wsRes.IsSuccess) return wsRes.Error!;
        var fullWs = wsRes.Value;

        var liveDraftRes = await draftRepository.LoadOrCreateDefaultAsync(fullWs, cancellationToken);
        if (!liveDraftRes.IsSuccess) return liveDraftRes.Error!;

        var dryClone = WorkspaceDraft.Rehydrate(liveDraftRes.Value.ToSnapshot(), workingDirectoryOverride: fullWs);
        var dryResults = new List<BatchDraftStepResult>(command.Steps.Count);
        for (int i = 0; i < command.Steps.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var stepRes = ApplyStep(dryClone, fullWs, i, command.Steps[i], dryResults);
            if (!stepRes.IsSuccess)
            {
                var failedOp = command.Steps[i]?.Op ?? "null";
                return stepRes.Error! with
                {
                    Description = $"[Step {i} ({failedOp})] {stepRes.Error!.Description}"
                };
            }
            dryResults.Add(stepRes.Value);
        }

        if (command.ValidateContent)
        {
            var issues = await contentValidator.ValidateDraftAsync(dryClone, fullWs, cancellationToken);
            var blocking = issues.Where(i => !string.Equals(i.Severity, "Warning", StringComparison.OrdinalIgnoreCase)).ToList();
            if (blocking.Count > 0)
            {
                var first = blocking[0];
                var msg = blocking.Count == 1
                    ? $"Draft validation failed on {first.ComponentId}.{first.SpecId}: {first.Message}"
                    : $"Draft validation failed ({blocking.Count} issue(s)). First on {first.ComponentId}.{first.SpecId}: {first.Message}";
                return new Error(first.ErrorCode, msg, ErrorType.Validation, Hint: first.Hint);
            }
        }

        await draftRepository.SaveAsync(fullWs, dryClone, cancellationToken);

        var rawReadiness = dryClone.EvaluateReadiness();
        // When ValidateContent is true, ValidateDraftAsync already succeeded with 0 issues above — avoid running it twice.
        var readiness = command.ValidateContent
            ? rawReadiness
            : await CheckDraftReadinessHandler.EnrichReadinessWithValidationAsync(
                workingDirectoryProvider, contentValidator, dryClone, fullWs, rawReadiness, cancellationToken);

        return new BatchDraftMutationsResponse(
            WorkspacePath: fullWs,
            StepsApplied: dryResults.Count,
            Results: dryResults,
            Readiness: readiness);
    }

    private Result<BatchDraftStepResult> ApplyStep(
        WorkspaceDraft draft,
        string fullWs,
        int stepIndex,
        DraftBatchStep step,
        IReadOnlyList<BatchDraftStepResult> priorResults)
    {
        if (step is null)
            return new Error("Json.ParseError", $"Batch step at index {stepIndex} cannot be null.", ErrorType.Validation);

        var op = (step.Op ?? string.Empty).Trim().ToLowerInvariant();
        if (!TryResolveRef(step.ComponentId, priorResults, "componentId", out var compId, out var refErr))
            return refErr!;
        if (!TryResolveRef(step.TargetComponentId, priorResults, "targetComponentId", out var targetCompId, out refErr))
            return refErr!;
        if (!TryResolveRef(step.SpecId, priorResults, "specId", out var specId, out refErr))
            return refErr!;

        Result<DraftMutationOutcome> outcomeRes;
        switch (op)
        {
            case "clear-components":
            {
                var ids = draft.Components.Select(c => c.Id).ToList();
                foreach (var id in ids)
                {
                    var rmRes = draft.RemoveComponent(id);
                    if (!rmRes.IsSuccess) return rmRes.Error!;
                }
                var snap = draft.ToSnapshot() with { WorkingDirectory = fullWs };
                outcomeRes = Result<DraftMutationOutcome>.Success(new DraftMutationOutcome(
                    "clear-components", $"Cleared {ids.Count} component(s).", null, null, snap));
                break;
            }

            case "replace":
            {
                if (step.ReplacementDraft is null)
                    return DraftErrors.InvalidInput("'replace' requires replacementDraft.");
                var normRes = DraftValidationHelpers.NormalizeSnapshotFilePaths(
                    workingDirectoryProvider, fullWs, step.ReplacementDraft, requireExists: false);
                if (!normRes.IsSuccess) return normRes.Error!;
                var replaced = WorkspaceDraft.Rehydrate(normRes.Value, workingDirectoryOverride: fullWs);
                outcomeRes = Result<DraftMutationOutcome>.Success(draft.ReplaceFrom(replaced));
                break;
            }

            default:
            {
                var mutationRes = TryBuildMutation(op, step, compId, targetCompId, specId);
                if (!mutationRes.IsSuccess) return mutationRes.Error!;
                outcomeRes = DraftMutationExecutor.Execute(draft, workingDirectoryProvider, fullWs, mutationRes.Value);
                break;
            }
        }

        if (!outcomeRes.IsSuccess)
            return outcomeRes.Error!;

        var o = outcomeRes.Value;
        return new BatchDraftStepResult(stepIndex, o.Op, o.Summary, o.TargetComponentId, o.TargetSpecId);
    }

    private static Result<DraftMutation> TryBuildMutation(
        string op,
        DraftBatchStep step,
        string? compId,
        string? targetCompId,
        string? specId)
    {
        switch (op)
        {
            case "patch-meta":
                return new DraftMutation.PatchMeta(
                    Title: step.Title,
                    HasTitle: step.HasTitle || step.Title is not null,
                    Description: step.Description,
                    HasDescription: step.HasDescription || step.Description is not null,
                    WorkflowMode: step.WorkflowMode,
                    UsePdfExtraction: step.UsePdfExtraction,
                    AllowPlaceholdersOnFinalize: step.AllowPlaceholdersOnFinalize,
                    SourceText: step.SourceText,
                    HasSourceText: step.HasSourceText || step.SourceText is not null);

            case "add-comp":
                if (!DraftEnumParser.TryParseComponentKind(step.Kind, out var parsedKind))
                    return DraftErrors.InvalidInput($"'add-comp' requires kind to be 'article' or 'quiz' (got '{step.Kind ?? ""}').");
                return new DraftMutation.AddComponent(parsedKind, step.Title);

            case "rename-comp":
                if (string.IsNullOrWhiteSpace(compId) || string.IsNullOrWhiteSpace(step.Title))
                    return DraftErrors.InvalidInput("'rename-comp' requires componentId and a non-empty title.");
                return new DraftMutation.RenameComponent(compId, step.Title);

            case "rm-comp":
                if (string.IsNullOrWhiteSpace(compId))
                    return DraftErrors.InvalidInput("'rm-comp' requires componentId.");
                return new DraftMutation.RemoveComponent(compId);

            case "move-comp":
                if (string.IsNullOrWhiteSpace(compId) || !step.Index.HasValue)
                    return DraftErrors.InvalidInput("'move-comp' requires componentId and index (0-based).");
                return new DraftMutation.MoveComponent(compId, step.Index.Value);

            case "add-spec":
            {
                if (string.IsNullOrWhiteSpace(compId) || string.IsNullOrWhiteSpace(step.Topic))
                    return DraftErrors.InvalidInput("'add-spec' requires componentId and topic.");
                var contentMode = ResolveStepContentMode(step);
                return new DraftMutation.AddSpec(
                    ComponentId: compId,
                    Topic: step.Topic,
                    Quantity: step.Quantity <= 0 ? 1 : step.Quantity,
                    Subtype: step.Subtype,
                    Modes: step.Modes,
                    Notes: step.Notes,
                    ContentMode: contentMode,
                    Data: step.Data,
                    BodyFile: step.BodyFile,
                    SpecId: specId);
            }

            case "update-spec":
                if (string.IsNullOrWhiteSpace(compId) || string.IsNullOrWhiteSpace(specId))
                    return DraftErrors.InvalidInput("'update-spec' requires componentId and specId.");
                return new DraftMutation.UpdateSpec(
                    ComponentId: compId,
                    SpecId: specId,
                    Subtype: step.Subtype,
                    HasSubtype: step.HasSubtype || step.Subtype is not null,
                    Notes: step.Notes,
                    HasNotes: step.HasNotes || step.Notes is not null,
                    Modes: step.Modes,
                    HasModes: step.HasModes || step.Modes is not null);

            case "rm-spec":
                if (string.IsNullOrWhiteSpace(compId) || string.IsNullOrWhiteSpace(specId))
                    return DraftErrors.InvalidInput("'rm-spec' requires componentId and specId.");
                return new DraftMutation.RemoveSpec(compId, specId);

            case "move-spec":
                if (string.IsNullOrWhiteSpace(compId) || string.IsNullOrWhiteSpace(specId) || !step.Index.HasValue)
                    return DraftErrors.InvalidInput("'move-spec' requires componentId, specId, and index (0-based).");
                return new DraftMutation.MoveSpec(compId, specId, step.Index.Value);

            case "clone-spec":
                if (string.IsNullOrWhiteSpace(compId) || string.IsNullOrWhiteSpace(specId))
                    return DraftErrors.InvalidInput("'clone-spec' requires componentId and specId.");
                return new DraftMutation.CloneSpec(compId, specId);

            case "move-spec-to":
                if (string.IsNullOrWhiteSpace(compId) || string.IsNullOrWhiteSpace(specId) || string.IsNullOrWhiteSpace(targetCompId))
                    return DraftErrors.InvalidInput("'move-spec-to' requires componentId, specId, and targetComponentId.");
                return new DraftMutation.MoveSpecTo(compId, specId, targetCompId, step.Index);

            case "set-content":
            {
                if (string.IsNullOrWhiteSpace(compId) || string.IsNullOrWhiteSpace(specId))
                    return DraftErrors.InvalidInput("'set-content' requires componentId and specId.");
                var contentMode = ResolveStepContentMode(step);
                if (!contentMode.HasValue)
                    return DraftErrors.InvalidInput("'set-content' requires data, bodyFile, or clearContent=true.");
                return new DraftMutation.SetSpecContent(compId, specId, contentMode.Value, step.Data, step.BodyFile);
            }

            default:
                return DraftErrors.InvalidOp(step.Op ?? string.Empty);
        }
    }

    private static BlueprintContentMode? ResolveStepContentMode(DraftBatchStep step)
    {
        if (step.ClearContent)
            return BlueprintContentMode.None;
        if (!string.IsNullOrWhiteSpace(step.BodyFile))
            return BlueprintContentMode.BodyFile;
        if (step.Data is { ValueKind: JsonValueKind.Object })
            return BlueprintContentMode.Data;
        return null;
    }

    private static bool TryResolveRef(
        string? raw,
        IReadOnlyList<BatchDraftStepResult> priorResults,
        string fieldName,
        out string? resolved,
        out Error? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            resolved = raw;
            return true;
        }

        var trimmed = raw.Trim();
        if (!trimmed.StartsWith('$'))
        {
            resolved = trimmed;
            return true;
        }

        if (trimmed.Equals("$prev.compId", StringComparison.OrdinalIgnoreCase))
        {
            if (priorResults.Count > 0 && !string.IsNullOrWhiteSpace(priorResults[^1].TargetComponentId))
            {
                resolved = priorResults[^1].TargetComponentId;
                return true;
            }
        }
        else if (trimmed.Equals("$prev.specId", StringComparison.OrdinalIgnoreCase))
        {
            if (priorResults.Count > 0 && !string.IsNullOrWhiteSpace(priorResults[^1].TargetSpecId))
            {
                resolved = priorResults[^1].TargetSpecId;
                return true;
            }
        }
        else
        {
            var dotIdx = trimmed.IndexOf('.');
            if (dotIdx > 1 && int.TryParse(trimmed[1..dotIdx], out int idx) && idx >= 0 && idx < priorResults.Count)
            {
                var suffix = trimmed[(dotIdx + 1)..];
                if (suffix.Equals("compId", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(priorResults[idx].TargetComponentId))
                {
                    resolved = priorResults[idx].TargetComponentId;
                    return true;
                }
                if (suffix.Equals("specId", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(priorResults[idx].TargetSpecId))
                {
                    resolved = priorResults[idx].TargetSpecId;
                    return true;
                }
            }
        }

        resolved = null;
        error = new Error(
            "Draft.InvalidBatchReference",
            $"Could not resolve batch reference '{trimmed}' for '{fieldName}'. Ensure the referenced prior step exists and produced a matching ID.",
            ErrorType.Validation);
        return false;
    }
}
