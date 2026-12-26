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
    IDraftContentValidator contentValidator,
    GenerateScaffoldHandler? generateScaffoldHandler = null,
    WorkspaceApplyHandler? workspaceApplyHandler = null,
    ReconcileRefKeyWorkflow? reconcileRefKeyWorkflow = null,
    IStoragePathProvider? storagePathProvider = null)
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
                var contentIssues = await contentValidator.ValidateDraftAsync(loadedDraft, fullWs, cancellationToken, checkEmptyStructure: true);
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
            var contentIssues = await contentValidator.ValidateDraftAsync(projected, fullWs, cancellationToken, checkEmptyStructure: true);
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

        // Preserve user/workspace preferences (and existing taxonomy when not specified in synced source)
        var projectedSnap = projected.ToSnapshot();
        var mergedSnap = projectedSnap with
        {
            Subject = !string.IsNullOrWhiteSpace(projectedSnap.Subject) ? projectedSnap.Subject : existingSnap.Subject,
            Topic = !string.IsNullOrWhiteSpace(projectedSnap.Topic) ? projectedSnap.Topic : existingSnap.Topic,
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

        // Auto-Ready: compile valid synced drafts directly into local session DB in-place
        if (generateScaffoldHandler is not null &&
            workspaceApplyHandler is not null &&
            mergedDraft.EvaluateReadiness().IsReady)
        {
            await TryAutoCompileLocalSessionAsync(fullWs, mergedDraft, cancellationToken);
        }

        bool agentsExists = workingDirectoryProvider.FileExists(Path.Combine(fullWs, "AGENTS.md"));
        return new GetDraftResponse(fullWs, mergedDraft.ToSnapshot(agentsMdExistsOverride: agentsExists) with { WorkingDirectory = fullWs }, warningsOut);
    }

    private async Task TryAutoCompileLocalSessionAsync(
        string fullWs,
        WorkspaceDraft draft,
        CancellationToken cancellationToken)
    {
        try
        {
            var scaffoldRes = await generateScaffoldHandler!.HandleAsync(
                new GenerateScaffoldCommand(
                    AllowPlaceholders: false,
                    BaseDirectoryOverride: fullWs,
                    Blueprint: draft.ToBlueprint(allowPlaceholdersOverride: false)),
                cancellationToken);
            if (!scaffoldRes.IsSuccess || string.IsNullOrWhiteSpace(scaffoldRes.Value.RawJson))
                return;

            var irLoadRes = await sessionIrLoader.LoadJsonAsync(
                scaffoldRes.Value.RawJson,
                fullWs,
                sourceLabel: "draft-session.json",
                cancellationToken);
            if (!irLoadRes.IsSuccess || irLoadRes.Spec is null)
                return;

            string? existingSessionId = !string.IsNullOrWhiteSpace(draft.PublishedSessionId)
                ? draft.PublishedSessionId.Trim()
                : null;
            var dirName = Path.GetFileName(fullWs.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (existingSessionId is null && dirName.StartsWith("Session_", StringComparison.Ordinal))
                existingSessionId = dirName;

            // Only auto-compile in-place for tracked/managed sessions; leave standalone/unmanaged folders as drafts
            if (existingSessionId is null)
                return;

            var applyWorkDir = string.Equals(dirName, existingSessionId, StringComparison.Ordinal)
                ? fullWs
                : (storagePathProvider?.SessionsDirectory ?? Path.Combine(fullWs, ".meloberry", "workspaces"));

            var applyRes = await workspaceApplyHandler!.HandleAsync(
                new ApplyWorkspaceSpecCommand(
                    JsonFilePath: null,
                    WorkingDirectory: applyWorkDir,
                    AssetBaseDirectoryOverride: fullWs,
                    PreParsedSpec: irLoadRes.Spec,
                    ExistingSessionId: existingSessionId,
                    DeferPostPersistLint: false),
                cancellationToken);

            if (applyRes.IsSuccess && !string.IsNullOrWhiteSpace(applyRes.Value.TargetId))
            {
                if (reconcileRefKeyWorkflow is not null)
                    await reconcileRefKeyWorkflow.ReconcileWorkspaceAsync(applyRes.Value.TargetId, applyRes.Value.InMemorySession, cancellationToken);

                if (!string.Equals(draft.PublishedSessionId, applyRes.Value.TargetId, StringComparison.Ordinal))
                {
                    draft.BindPublishedSession(applyRes.Value.TargetId);
                    await draftRepository.SaveAsync(fullWs, draft, cancellationToken);
                }
            }
        }
        catch
        {
            // Auto-compile on sync is best-effort; explicit finalize surfaces full diagnostics.
        }
    }
}
