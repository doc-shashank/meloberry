using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Drafting;
using Meloberry.Application.Kernel;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Drafting.Scaffolding;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Orchestration;

public sealed record SyncDraftFromSourceCommand(
    string Target,
    string? WorkspacePath = null,
    bool DryRun = false);

public sealed class SyncDraftFromSourceHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IDraftRepository draftRepository,
    IWorkspaceRepository workspaceRepository,
    ISessionIrLoader sessionIrLoader,
    IDraftContentValidator contentValidator)
{
    public async Task<Result<GetDraftResponse>> HandleAsync(
        SyncDraftFromSourceCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (string.IsNullOrWhiteSpace(command.Target))
            return new Error("Cli.InvalidArgs", "Provide a canonical Session IR file (./session.json) or Session_* workspace ID to sync.", ErrorType.Validation);

        var wsRes = DraftValidationHelpers.ResolveExistingWorkspace(workingDirectoryProvider, command.WorkspacePath);
        if (!wsRes.IsSuccess) return wsRes.Error!;
        var fullWs = wsRes.Value;

        var existingDraftRes = await draftRepository.LoadOrCreateDefaultAsync(fullWs, cancellationToken);
        if (!existingDraftRes.IsSuccess) return existingDraftRes.Error!;
        var existingSnap = existingDraftRes.Value.ToSnapshot();

        var target = command.Target.Trim();
        WorkspaceDraft? projected = null;

        // 1. Try existing SQLite workspace ID first
        if (target.StartsWith("Session_", StringComparison.Ordinal))
        {
            var sessionCtx = await workspaceRepository.FindSessionAsync(target, cancellationToken);
            if (sessionCtx is not null)
            {
                if (!command.DryRun)
                    DraftAssetMaterializer.CopyWorkspaceAssetsDirectory(sessionCtx.StorageDirectory, fullWs);
                projected = WorkspaceToDraftProjector.ProjectSession(sessionCtx.Session, fullWs);
            }
        }

        // 2. Otherwise load canonical JSON Session IR (session.json)
        var validationWarnings = new List<DiagnosticWarning>();
        if (projected is null)
        {
            var resolvedTarget = workingDirectoryProvider.ResolvePath(target);

            var loadRes = await sessionIrLoader.LoadFileAsync(resolvedTarget, fullWs, cancellationToken);
            var allIssues = loadRes.Issues
                .Select(i => new DraftSpecValidationIssue(
                    ComponentId: i.ComponentId ?? "$",
                    SpecId: i.SpecId ?? i.Path,
                    ErrorCode: i.ErrorCode,
                    Message: $"{i.Path}: {i.Message}",
                    Hint: i.Hint))
                .ToList();

            WorkspaceDraft? loadedDraft = loadRes.Document is not null
                ? DraftValidationHelpers.ProjectDocumentToDraft(loadRes.Document, fullWs)
                : null;

            if (loadedDraft is not null && allIssues.Count == 0)
            {
                CollectEmptyStructureIssues(loadedDraft, allIssues);
                var contentIssues = await contentValidator.ValidateDraftAsync(loadedDraft, fullWs, cancellationToken);
                foreach (var ci in contentIssues)
                {
                    if (string.Equals(ci.Severity, "Warning", StringComparison.OrdinalIgnoreCase))
                        validationWarnings.Add(new DiagnosticWarning(ci.ErrorCode, ci.Message, "Warning", ComponentId: ci.ComponentId, SpecId: ci.SpecId));
                    else
                        allIssues.Add(ci);
                }
            }

            if (allIssues.Count > 0)
            {
                var first = allIssues[0];
                var capped = allIssues.Take(50).ToList();
                var msg = allIssues.Count == 1
                    ? $"Session IR validation failed on {first.ComponentId}.{first.SpecId}: {first.Message}"
                    : $"Session IR validation failed ({allIssues.Count} issue(s)). First on {first.ComponentId}.{first.SpecId}: {first.Message}";
                var firstIrPath = loadRes.Issues.Count > 0 ? loadRes.Issues[0].Path : null;
                var errorType = first.ErrorCode.EndsWith(".NotFound", StringComparison.Ordinal)
                    ? ErrorType.NotFound
                    : ErrorType.Validation;
                return new Error(first.ErrorCode, msg, errorType, Path: firstIrPath, Hint: first.Hint,
                    Data: new DraftValidationErrorData(allIssues.Count, capped));
            }

            projected = loadedDraft!;
        }
        else if (command.DryRun)
        {
            var blocking = new List<DraftSpecValidationIssue>();
            CollectEmptyStructureIssues(projected, blocking);
            var contentIssues = await contentValidator.ValidateDraftAsync(projected, fullWs, cancellationToken);
            foreach (var ci in contentIssues)
            {
                if (string.Equals(ci.Severity, "Warning", StringComparison.OrdinalIgnoreCase))
                    validationWarnings.Add(new DiagnosticWarning(ci.ErrorCode, ci.Message, "Warning", ComponentId: ci.ComponentId, SpecId: ci.SpecId));
                else
                    blocking.Add(ci);
            }
            if (blocking.Count > 0)
            {
                var first = blocking[0];
                var capped = blocking.Take(50).ToList();
                var msg = blocking.Count == 1
                    ? $"Draft validation failed on {first.ComponentId}.{first.SpecId}: {first.Message}"
                    : $"Draft validation failed ({blocking.Count} issue(s)). First on {first.ComponentId}.{first.SpecId}: {first.Message}";
                var errorType = first.ErrorCode.EndsWith(".NotFound", StringComparison.Ordinal)
                    ? ErrorType.NotFound
                    : ErrorType.Validation;
                return new Error(first.ErrorCode, msg, errorType, Hint: first.Hint,
                    Data: new DraftValidationErrorData(blocking.Count, capped));
            }
        }

        // Preserve user/workspace preferences from existing draft
        var projectedSnap = projected.ToSnapshot();
        var mergedSnap = projectedSnap with
        {
            WorkflowMode = existingSnap.WorkflowMode,
            UsePdfExtraction = existingSnap.UsePdfExtraction,
            AllowPlaceholdersOnFinalize = existingSnap.AllowPlaceholdersOnFinalize,
            Attachments = existingSnap.Attachments,
            CopiedFolders = existingSnap.CopiedFolders,
            SourceText = existingSnap.SourceText,
            WorkingDirectory = fullWs,
            PublishedSessionId = existingSnap.PublishedSessionId
        };

        var warningsOut = validationWarnings.Count > 0 ? validationWarnings : null;
        var mergedDraft = WorkspaceDraft.Rehydrate(mergedSnap, workingDirectoryOverride: fullWs);
        if (command.DryRun)
        {
            bool dryAgentsExists = workingDirectoryProvider.FileExists(Path.Combine(fullWs, "AGENTS.md"));
            return new GetDraftResponse(fullWs, mergedDraft.ToSnapshot(agentsMdExistsOverride: dryAgentsExists) with { WorkingDirectory = fullWs }, warningsOut);
        }

        await draftRepository.SaveAsync(fullWs, mergedDraft, cancellationToken);

        bool agentsExists = workingDirectoryProvider.FileExists(Path.Combine(fullWs, "AGENTS.md"));
        return new GetDraftResponse(fullWs, mergedDraft.ToSnapshot(agentsMdExistsOverride: agentsExists) with { WorkingDirectory = fullWs }, warningsOut);
    }

    private static void CollectEmptyStructureIssues(WorkspaceDraft draft, List<DraftSpecValidationIssue> issues)
    {
        if (draft.Components.Count == 0)
        {
            issues.Add(new DraftSpecValidationIssue(
                "$",
                "components",
                "Lint.EmptySession",
                "Session must contain at least one component.",
                "Add at least one article or quiz component to 'components[]'."));
            return;
        }

        foreach (var comp in draft.Components)
        {
            if (comp.OrderedItems is null || comp.OrderedItems.Count == 0)
            {
                var expectedField = comp.Kind == BlueprintComponentKind.Article ? "blocks[]" : "questions[]";
                issues.Add(new DraftSpecValidationIssue(
                    comp.Id,
                    comp.Id,
                    "Lint.EmptyComponent",
                    $"Component '{comp.Id}' has no items. Provide at least one entry in '{expectedField}'.",
                    $"Populate '{expectedField}' for component '{comp.Id}' or remove the empty component."));
            }
        }
    }
}
