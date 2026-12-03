using Meloberry.Application.Abstractions;
using Meloberry.Domain.Common;
using Meloberry.Domain.Drafts;
using Meloberry.Domain.Scaffolding;

namespace Meloberry.Application.UseCases.Drafts;

public sealed record DraftBatchStep(
    string Op,
    string? Title = null,
    bool HasTitle = false,
    string? Description = null,
    bool HasDescription = false,
    BlueprintContainerKind? Container = null,
    DraftAuthoringFormat? AuthoringFormat = null,
    DraftWorkflowMode? WorkflowMode = null,
    bool? UseMelomgForPdfs = null,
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
    string? RawMarkdown = null,
    string? FilePath = null,
    string? ImagePath = null,
    string? Caption = null,
    string? Alt = null,
    bool ClearContent = false,
    WorkspaceDraftSnapshot? ReplacementDraft = null);

public sealed record BatchDraftMutationsCommand(
    string? WorkspacePath,
    IReadOnlyList<DraftBatchStep> Steps,
    int PaceMs = 0,
    bool EmitSignal = false,
    string? SignalDirectory = null,
    string? Source = null,
    bool ValidateContent = true,
    bool PublishBusEvents = true);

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
    IBuildSignalWriter? signalWriter = null,
    ISignalPolicy? signalPolicy = null,
    IWorkspaceEventBus? eventBus = null,
    IDraftContentValidator? contentValidator = null)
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

        var liveDraft = await draftRepository.LoadOrCreateDefaultAsync(fullWs, cancellationToken);

        // Phase 1: Dry-run all steps against an in-memory clone before touching disk or GUI.
        var dryClone = WorkspaceDraft.Rehydrate(liveDraft.ToSnapshot(), workingDirectoryOverride: fullWs);
        var dryResults = new List<BatchDraftStepResult>(command.Steps.Count);
        for (int i = 0; i < command.Steps.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var stepRes = ApplyStep(dryClone, fullWs, i, command.Steps[i], dryResults);
            if (!stepRes.IsSuccess)
            {
                return stepRes.Error! with
                {
                    Description = $"[Step {i} ({command.Steps[i].Op})] {stepRes.Error!.Description}"
                };
            }
            dryResults.Add(stepRes.Value);
        }

        if (command.ValidateContent && contentValidator is not null)
        {
            var issues = await contentValidator.ValidateDraftAsync(dryClone, fullWs, cancellationToken);
            if (issues.Count > 0)
            {
                var first = issues[0];
                var msg = issues.Count == 1
                    ? $"Draft validation failed on {first.ComponentId}.{first.SpecId}: {first.Message}"
                    : $"Draft validation failed ({issues.Count} issue(s)). First on {first.ComponentId}.{first.SpecId}: {first.Message}";
                return new Error(first.ErrorCode, msg, ErrorType.Validation, Hint: first.Hint);
            }
        }

        // Phase 2: Paced replay onto the live draft, emitting live GUI events per step.
        int effectivePaceMs = command.PaceMs <= 0
            ? 0
            : Math.Min(command.PaceMs, Math.Max(40, 8000 / Math.Max(1, command.Steps.Count)));

        bool isMcp = string.Equals(command.Source, "mcp", StringComparison.OrdinalIgnoreCase);
        bool autoSignal = !isMcp && signalPolicy?.IsAutoSignalEnabled == true;
        bool shouldEmitFileSignal = command.EmitSignal || !string.IsNullOrWhiteSpace(command.SignalDirectory) || autoSignal;
        var effectiveSignalDir = command.SignalDirectory ?? signalPolicy?.DefaultSignalDirectory ?? fullWs;

        var preBatchSnapshot = liveDraft.ToSnapshot();
        var replayResults = new List<BatchDraftStepResult>(command.Steps.Count);
        bool anyStepSaved = false;
        try
        {
            for (int i = 0; i < command.Steps.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var stepRes = ApplyStep(liveDraft, fullWs, i, command.Steps[i], replayResults);
                if (!stepRes.IsSuccess)
                    return stepRes.Error!;

                var outcome = stepRes.Value;
                replayResults.Add(outcome);

                await draftRepository.SaveAsync(fullWs, liveDraft, cancellationToken);
                anyStepSaved = true;

                string? signalPath = null;
                if (shouldEmitFileSignal && signalWriter is not null)
                {
                    signalPath = await signalWriter.WriteDraftUpdatedSignalAsync(
                        new DraftSignalRequest(
                            WorkspacePath: fullWs,
                            Op: outcome.Op,
                            Summary: outcome.Summary,
                            TargetComponentId: outcome.TargetComponentId,
                            TargetSpecId: outcome.TargetSpecId,
                            Source: command.Source ?? "batch",
                            SignalDirectory: effectiveSignalDir),
                        cancellationToken);
                }

                if (command.PublishBusEvents)
                {
                    eventBus?.PublishDraftUpdated(new DraftUpdatedEvent(
                        WorkspacePath: fullWs,
                        Op: outcome.Op,
                        Summary: outcome.Summary,
                        TargetComponentId: outcome.TargetComponentId,
                        TargetSpecId: outcome.TargetSpecId,
                        Source: command.Source ?? "batch",
                        SignalPath: signalPath));
                }

                if (effectivePaceMs > 0 && i < command.Steps.Count - 1)
                    await Task.Delay(effectivePaceMs, cancellationToken);
            }
        }
        catch
        {
            if (anyStepSaved)
            {
                var restored = WorkspaceDraft.Rehydrate(preBatchSnapshot, workingDirectoryOverride: fullWs);
                await draftRepository.SaveAsync(fullWs, restored, CancellationToken.None);

                string? rollbackSignalPath = null;
                if (shouldEmitFileSignal && signalWriter is not null)
                {
                    rollbackSignalPath = await signalWriter.WriteDraftUpdatedSignalAsync(
                        new DraftSignalRequest(
                            WorkspacePath: fullWs,
                            Op: "rollback",
                            Summary: "Rolled back interrupted batch draft update.",
                            Source: command.Source ?? "batch",
                            SignalDirectory: effectiveSignalDir),
                        CancellationToken.None);
                }

                if (command.PublishBusEvents)
                {
                    eventBus?.PublishDraftUpdated(new DraftUpdatedEvent(
                        WorkspacePath: fullWs,
                        Op: "rollback",
                        Summary: "Rolled back interrupted batch draft update.",
                        Source: command.Source ?? "batch",
                        SignalPath: rollbackSignalPath));
                }
            }
            throw;
        }

        var rawReadiness = liveDraft.EvaluateReadiness();
        var enrichedReadiness = await CheckDraftReadinessHandler.EnrichReadinessWithValidationAsync(
            workingDirectoryProvider, contentValidator, liveDraft, fullWs, rawReadiness, cancellationToken);

        return new BatchDraftMutationsResponse(
            WorkspacePath: fullWs,
            StepsApplied: replayResults.Count,
            Results: replayResults,
            Readiness: enrichedReadiness);
    }

    private Result<BatchDraftStepResult> ApplyStep(
        WorkspaceDraft draft,
        string fullWs,
        int stepIndex,
        DraftBatchStep step,
        IReadOnlyList<BatchDraftStepResult> priorResults)
    {
        var op = (step.Op ?? string.Empty).Trim().ToLowerInvariant();
        var compId = ResolveRef(step.ComponentId, priorResults, isComponent: true);
        var targetCompId = ResolveRef(step.TargetComponentId, priorResults, isComponent: true);
        var specId = ResolveRef(step.SpecId, priorResults, isComponent: false);

        Result<DraftMutationOutcome> outcomeRes;
        switch (op)
        {
            case "patch-meta":
                outcomeRes = draft.PatchMetadata(
                    step.Title, step.HasTitle || step.Title is not null,
                    step.Description, step.HasDescription || step.Description is not null,
                    step.Container, step.AuthoringFormat, step.WorkflowMode,
                    step.UseMelomgForPdfs, step.AllowPlaceholdersOnFinalize,
                    step.SourceText, step.HasSourceText || step.SourceText is not null);
                break;

            case "add-comp":
            {
                var rawKind = (step.Kind ?? string.Empty).Trim().ToLowerInvariant();
                BlueprintComponentKind kind;
                if (rawKind == "article")
                    kind = BlueprintComponentKind.Article;
                else if (rawKind == "quiz")
                    kind = BlueprintComponentKind.Quiz;
                else
                    return new Error("Cli.InvalidArgs", $"'add-comp' requires kind to be 'article' or 'quiz' (got '{step.Kind ?? ""}').", ErrorType.Validation);

                outcomeRes = draft.AddComponent(kind, step.Title);
                break;
            }

            case "rename-comp":
                if (string.IsNullOrWhiteSpace(compId) || string.IsNullOrWhiteSpace(step.Title))
                    return new Error("Cli.InvalidArgs", "'rename-comp' requires componentId and a non-empty title.", ErrorType.Validation);
                outcomeRes = draft.RenameComponent(compId, step.Title);
                break;

            case "rm-comp":
                if (string.IsNullOrWhiteSpace(compId))
                    return new Error("Cli.InvalidArgs", "'rm-comp' requires componentId.", ErrorType.Validation);
                outcomeRes = draft.RemoveComponent(compId);
                break;

            case "move-comp":
                if (string.IsNullOrWhiteSpace(compId) || !step.Index.HasValue)
                    return new Error("Cli.InvalidArgs", "'move-comp' requires componentId and index (0-based).", ErrorType.Validation);
                outcomeRes = draft.MoveComponent(compId, step.Index.Value);
                break;

            case "clear-components":
            {
                var ids = draft.ResolveActiveComponents().Select(c => c.Id).ToList();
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

            case "add-spec":
            {
                if (string.IsNullOrWhiteSpace(compId) || string.IsNullOrWhiteSpace(step.Topic))
                    return new Error("Cli.InvalidArgs", "'add-spec' requires componentId and topic.", ErrorType.Validation);

                var contentRes = BuildStepContent(fullWs, step);
                if (!contentRes.IsSuccess) return contentRes.Error!;

                outcomeRes = draft.AddSpec(
                    compId,
                    step.Topic,
                    step.Quantity <= 0 ? 1 : step.Quantity,
                    step.Subtype,
                    step.Modes,
                    step.Notes,
                    contentRes.Value);
                break;
            }

            case "update-spec":
                if (string.IsNullOrWhiteSpace(compId) || string.IsNullOrWhiteSpace(specId))
                    return new Error("Cli.InvalidArgs", "'update-spec' requires componentId and specId.", ErrorType.Validation);
                outcomeRes = draft.UpdateSpec(
                    compId,
                    specId,
                    step.Subtype, step.HasSubtype || step.Subtype is not null,
                    step.Notes, step.HasNotes || step.Notes is not null,
                    step.Modes, step.HasModes || step.Modes is not null);
                break;

            case "rm-spec":
                if (string.IsNullOrWhiteSpace(compId) || string.IsNullOrWhiteSpace(specId))
                    return new Error("Cli.InvalidArgs", "'rm-spec' requires componentId and specId.", ErrorType.Validation);
                outcomeRes = draft.RemoveSpec(compId, specId);
                break;

            case "move-spec":
                if (string.IsNullOrWhiteSpace(compId) || string.IsNullOrWhiteSpace(specId) || !step.Index.HasValue)
                    return new Error("Cli.InvalidArgs", "'move-spec' requires componentId, specId, and index.", ErrorType.Validation);
                outcomeRes = draft.MoveSpec(compId, specId, step.Index.Value);
                break;

            case "clone-spec":
                if (string.IsNullOrWhiteSpace(compId) || string.IsNullOrWhiteSpace(specId))
                    return new Error("Cli.InvalidArgs", "'clone-spec' requires componentId and specId.", ErrorType.Validation);
                outcomeRes = draft.CloneSpec(compId, specId);
                break;

            case "move-spec-to":
                if (string.IsNullOrWhiteSpace(compId) || string.IsNullOrWhiteSpace(specId) || string.IsNullOrWhiteSpace(targetCompId))
                    return new Error("Cli.InvalidArgs", "'move-spec-to' requires componentId, specId, and targetComponentId.", ErrorType.Validation);
                outcomeRes = draft.MoveSpecTo(compId, specId, targetCompId, step.Index);
                break;

            case "set-content":
            {
                if (string.IsNullOrWhiteSpace(compId) || string.IsNullOrWhiteSpace(specId))
                    return new Error("Cli.InvalidArgs", "'set-content' requires componentId and specId.", ErrorType.Validation);

                var contentRes = BuildStepContent(fullWs, step, requireContentSource: true);
                if (!contentRes.IsSuccess) return contentRes.Error!;
                outcomeRes = draft.SetSpecContent(compId, specId, contentRes.Value ?? new BlueprintContentSource(BlueprintContentMode.None));
                break;
            }

            case "replace":
            {
                if (step.ReplacementDraft is null)
                    return new Error("Cli.InvalidArgs", "'replace' requires replacementDraft.", ErrorType.Validation);
                var normRes = DraftValidationHelpers.NormalizeSnapshotFilePaths(
                    workingDirectoryProvider, fullWs, step.ReplacementDraft, requireExists: false);
                if (!normRes.IsSuccess) return normRes.Error!;
                var replaced = WorkspaceDraft.Rehydrate(normRes.Value, workingDirectoryOverride: fullWs);
                outcomeRes = Result<DraftMutationOutcome>.Success(draft.ReplaceFrom(replaced));
                break;
            }

            default:
                return DraftErrors.InvalidOp(step.Op ?? string.Empty);
        }

        if (!outcomeRes.IsSuccess)
            return outcomeRes.Error!;

        var o = outcomeRes.Value;
        return new BatchDraftStepResult(stepIndex, o.Op, o.Summary, o.TargetComponentId, o.TargetSpecId);
    }

    private Result<BlueprintContentSource?> BuildStepContent(string fullWs, DraftBatchStep step, bool requireContentSource = false)
    {
        if (step.ClearContent)
            return new BlueprintContentSource(BlueprintContentMode.None);

        if (!string.IsNullOrWhiteSpace(step.ImagePath))
        {
            var imgRes = DraftValidationHelpers.ValidateAndNormalizeWorkspaceFile(
                workingDirectoryProvider, fullWs, step.ImagePath, isImage: true, requireExists: true);
            if (!imgRes.IsSuccess) return imgRes.Error!;
            return new BlueprintContentSource(
                Mode: BlueprintContentMode.ImageFile,
                RawText: string.IsNullOrWhiteSpace(step.RawMarkdown) ? null : step.RawMarkdown,
                ImagePath: imgRes.Value,
                Caption: string.IsNullOrWhiteSpace(step.Caption) ? null : step.Caption.Trim(),
                AltText: string.IsNullOrWhiteSpace(step.Alt) ? null : step.Alt.Trim());
        }

        if (!string.IsNullOrWhiteSpace(step.FilePath))
        {
            var mdRes = DraftValidationHelpers.ValidateAndNormalizeWorkspaceFile(
                workingDirectoryProvider, fullWs, step.FilePath, isImage: false, requireExists: true);
            if (!mdRes.IsSuccess) return mdRes.Error!;
            return new BlueprintContentSource(
                Mode: BlueprintContentMode.MarkdownFile,
                MarkdownFilePath: mdRes.Value);
        }

        if (step.RawMarkdown is not null)
        {
            return new BlueprintContentSource(
                Mode: BlueprintContentMode.RawText,
                RawText: step.RawMarkdown);
        }

        if (requireContentSource)
        {
            return new Error("Cli.InvalidArgs", "'set-content' requires rawMarkdown, filePath, imagePath, or clearContent=true.", ErrorType.Validation);
        }

        return (BlueprintContentSource?)null;
    }

    private static string? ResolveRef(string? raw, IReadOnlyList<BatchDraftStepResult> priorResults, bool isComponent)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return raw;

        var trimmed = raw.Trim();
        if (!trimmed.StartsWith('$'))
            return trimmed;

        if (trimmed.Equals("$prev.compId", StringComparison.OrdinalIgnoreCase) && priorResults.Count > 0)
            return priorResults[^1].TargetComponentId ?? trimmed;

        if (trimmed.Equals("$prev.specId", StringComparison.OrdinalIgnoreCase) && priorResults.Count > 0)
            return priorResults[^1].TargetSpecId ?? trimmed;

        var dotIdx = trimmed.IndexOf('.');
        if (dotIdx > 1 && int.TryParse(trimmed[1..dotIdx], out int idx) && idx >= 0 && idx < priorResults.Count)
        {
            var suffix = trimmed[(dotIdx + 1)..];
            if (suffix.Equals("compId", StringComparison.OrdinalIgnoreCase))
                return priorResults[idx].TargetComponentId ?? trimmed;
            if (suffix.Equals("specId", StringComparison.OrdinalIgnoreCase))
                return priorResults[idx].TargetSpecId ?? trimmed;
        }

        return isComponent ? trimmed : trimmed;
    }
}
