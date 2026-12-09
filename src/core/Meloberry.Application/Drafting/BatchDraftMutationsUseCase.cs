using Meloberry.Application.AgentBridge;
using Meloberry.Application.Kernel;
using Meloberry.Domain.ContentSpecs.Ir;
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
    bool EmitSignal = false,
    string? SignalDirectory = null,
    string? Source = null,
    bool ValidateContent = true,
    bool PublishBusEvents = true,
    bool SuppressSignal = false);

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

        // Phase 2: Atomic single-save commit + single event emission.
        await draftRepository.SaveAsync(fullWs, dryClone, cancellationToken);

        var changedIds = new List<string>();
        var seenChangedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var stepResult in dryResults)
        {
            if (!string.IsNullOrWhiteSpace(stepResult.TargetComponentId) && seenChangedIds.Add(stepResult.TargetComponentId))
                changedIds.Add(stepResult.TargetComponentId);
            if (!string.IsNullOrWhiteSpace(stepResult.TargetSpecId) && seenChangedIds.Add(stepResult.TargetSpecId))
                changedIds.Add(stepResult.TargetSpecId);
        }

        var lastOutcome = dryResults[^1];
        var batchSummary = $"Applied {dryResults.Count} batch step(s).";

        var signalPath = await DraftSignalPublisher.PublishAsync(
            signalWriter,
            signalPolicy,
            eventBus,
            fullWs,
            op: "batch",
            summary: batchSummary,
            targetComponentId: lastOutcome.TargetComponentId,
            targetSpecId: lastOutcome.TargetSpecId,
            source: string.IsNullOrWhiteSpace(command.Source) ? "batch" : command.Source,
            emitSignal: command.EmitSignal,
            suppressSignal: command.SuppressSignal,
            signalDirectory: command.SignalDirectory,
            changedIds: changedIds,
            publishBusEvent: command.PublishBusEvents,
            cancellationToken: cancellationToken);

        var rawReadiness = dryClone.EvaluateReadiness();
        var enrichedReadiness = await CheckDraftReadinessHandler.EnrichReadinessWithValidationAsync(
            workingDirectoryProvider, contentValidator, dryClone, fullWs, rawReadiness, cancellationToken);

        return new BatchDraftMutationsResponse(
            WorkspacePath: fullWs,
            StepsApplied: dryResults.Count,
            Results: dryResults,
            Readiness: enrichedReadiness);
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
        var compId = ResolveRef(step.ComponentId, priorResults);
        var targetCompId = ResolveRef(step.TargetComponentId, priorResults);
        var specId = ResolveRef(step.SpecId, priorResults);

        Result<DraftMutationOutcome> outcomeRes;
        switch (op)
        {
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
            {
                BlueprintComponentKind? componentKind = null;
                if (op == "add-comp")
                {
                    if (!DraftEnumParser.TryParseComponentKind(step.Kind, out var parsedKind))
                        return new Error("Cli.InvalidArgs", $"'add-comp' requires kind to be 'article' or 'quiz' (got '{step.Kind ?? ""}').", ErrorType.Validation);
                    componentKind = parsedKind;
                }

                BlueprintContentSource? content = null;
                if (op == "add-spec")
                {
                    if (string.IsNullOrWhiteSpace(compId) || string.IsNullOrWhiteSpace(step.Topic))
                        return new Error("Cli.InvalidArgs", "'add-spec' requires componentId and topic.", ErrorType.Validation);
                }
                else if (op == "set-content")
                {
                    if (string.IsNullOrWhiteSpace(compId) || string.IsNullOrWhiteSpace(specId))
                        return new Error("Cli.InvalidArgs", "'set-content' requires componentId and specId.", ErrorType.Validation);
                }

                if (op is "add-spec" or "set-content")
                {
                    var contentRes = BuildStepContent(fullWs, step, requireContentSource: op == "set-content");
                    if (!contentRes.IsSuccess) return contentRes.Error!;
                    content = contentRes.Value;
                }

                outcomeRes = DraftMutationDispatcher.Dispatch(draft, new DraftMutationRequest(
                    Op: op,
                    Title: step.Title,
                    HasTitle: step.HasTitle || step.Title is not null,
                    Description: step.Description,
                    HasDescription: step.HasDescription || step.Description is not null,
                    Container: step.Container,
                    AuthoringFormat: step.AuthoringFormat,
                    WorkflowMode: step.WorkflowMode,
                    UseMelomgForPdfs: step.UseMelomgForPdfs,
                    AllowPlaceholdersOnFinalize: step.AllowPlaceholdersOnFinalize,
                    SourceText: step.SourceText,
                    HasSourceText: step.HasSourceText || step.SourceText is not null,
                    ComponentKind: componentKind,
                    ComponentId: compId,
                    TargetComponentId: targetCompId,
                    TargetIndex: step.Index,
                    SpecId: specId,
                    Topic: step.Topic,
                    Quantity: step.Quantity <= 0 ? 1 : step.Quantity,
                    Subtype: step.Subtype,
                    HasSubtype: step.HasSubtype || step.Subtype is not null,
                    Notes: step.Notes,
                    HasNotes: step.HasNotes || step.Notes is not null,
                    Modes: step.Modes,
                    HasModes: step.HasModes || step.Modes is not null,
                    Content: content));
                break;
            }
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
            var res = DraftMutationDispatcher.BuildValidatedContent(
                workingDirectoryProvider, fullWs, BlueprintContentMode.ImageFile,
                step.RawMarkdown, null, step.ImagePath, step.Caption, step.Alt);
            return res.IsSuccess ? (BlueprintContentSource?)res.Value : res.Error!;
        }

        if (!string.IsNullOrWhiteSpace(step.FilePath))
        {
            var res = DraftMutationDispatcher.BuildValidatedContent(
                workingDirectoryProvider, fullWs, BlueprintContentMode.MarkdownFile,
                null, step.FilePath, null, null, null);
            return res.IsSuccess ? (BlueprintContentSource?)res.Value : res.Error!;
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

    private static string? ResolveRef(string? raw, IReadOnlyList<BatchDraftStepResult> priorResults)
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

        return trimmed;
    }
}
