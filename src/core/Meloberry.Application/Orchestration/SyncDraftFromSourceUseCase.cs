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
    bool EmitSignal = false,
    string? SignalDirectory = null,
    string? Source = null,
    bool SuppressSignal = false,
    bool DryRun = false);

public sealed class SyncDraftFromSourceHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IDraftRepository draftRepository,
    IWorkspaceRepository workspaceRepository,
    ISessionIrLoader sessionIrLoader,
    IBuildSignalWriter signalWriter,
    IWorkspaceEventBus eventBus,
    ISignalPolicy signalPolicy,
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

        var existingDraft = await draftRepository.LoadOrCreateDefaultAsync(fullWs, cancellationToken);
        var existingSnap = existingDraft.ToSnapshot();

        var target = command.Target.Trim();
        WorkspaceDraft? projected = null;

        // 1. Try existing SQLite workspace ID first
        if (target.StartsWith("Session_", StringComparison.Ordinal))
        {
            var sessionCtx = await workspaceRepository.FindSessionAsync(target, cancellationToken);
            if (sessionCtx is not null)
            {
                if (!command.DryRun)
                    CopyWorkspaceAssetsIfNeeded(sessionCtx.StorageDirectory, fullWs);
                projected = WorkspaceToDraftProjector.ProjectSession(sessionCtx.Session, fullWs);
            }
        }

        // 2. Otherwise load canonical JSON Session IR (session.json)
        if (projected is null)
        {
            var resolvedTarget = Path.IsPathRooted(target)
                ? Path.GetFullPath(target)
                : Path.GetFullPath(Path.Combine(fullWs, target));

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
                ? ProjectDocumentToDraft(loadRes.Document, fullWs)
                : null;

            if (loadedDraft is not null && allIssues.Count == 0)
            {
                var contentIssues = await contentValidator.ValidateDraftAsync(loadedDraft, fullWs, cancellationToken);
                allIssues.AddRange(contentIssues);
            }

            if (allIssues.Count > 0)
            {
                var first = allIssues[0];
                var capped = allIssues.Take(50).ToList();
                var msg = allIssues.Count == 1
                    ? $"Session IR validation failed on {first.ComponentId}.{first.SpecId}: {first.Message}"
                    : $"Session IR validation failed ({allIssues.Count} issue(s)). First on {first.ComponentId}.{first.SpecId}: {first.Message}";
                var firstIrPath = loadRes.Issues.Count > 0 ? loadRes.Issues[0].Path : null;
                return new Error(first.ErrorCode, msg, ErrorType.Validation, Path: firstIrPath, Hint: first.Hint,
                    Data: new DraftValidationErrorData(allIssues.Count, capped));
            }

            projected = loadedDraft!;
        }
        else if (command.DryRun)
        {
            var contentIssues = await contentValidator.ValidateDraftAsync(projected, fullWs, cancellationToken);
            if (contentIssues.Count > 0)
            {
                var first = contentIssues[0];
                var capped = contentIssues.Take(50).ToList();
                var msg = contentIssues.Count == 1
                    ? $"Draft validation failed on {first.ComponentId}.{first.SpecId}: {first.Message}"
                    : $"Draft validation failed ({contentIssues.Count} issue(s)). First on {first.ComponentId}.{first.SpecId}: {first.Message}";
                return new Error(first.ErrorCode, msg, ErrorType.Validation, Hint: first.Hint,
                    Data: new DraftValidationErrorData(contentIssues.Count, capped));
            }
        }

        // Preserve user/workspace preferences from existing draft
        var projectedSnap = projected.ToSnapshot();
        var mergedSnap = projectedSnap with
        {
            WorkflowMode = existingSnap.WorkflowMode,
            UseMelomgForPdfs = existingSnap.UseMelomgForPdfs,
            AllowPlaceholdersOnFinalize = existingSnap.AllowPlaceholdersOnFinalize,
            Attachments = existingSnap.Attachments,
            CopiedFolders = existingSnap.CopiedFolders,
            SourceText = existingSnap.SourceText,
            WorkingDirectory = fullWs
        };

        var mergedDraft = WorkspaceDraft.Rehydrate(mergedSnap, workingDirectoryOverride: fullWs);
        if (command.DryRun)
        {
            bool dryAgentsExists = workingDirectoryProvider.FileExists(Path.Combine(fullWs, "AGENTS.md"));
            return new GetDraftResponse(fullWs, mergedDraft.ToSnapshot(agentsMdExistsOverride: dryAgentsExists) with { WorkingDirectory = fullWs });
        }

        await draftRepository.SaveAsync(fullWs, mergedDraft, cancellationToken);

        string? signalPath = null;
        bool autoSignal = signalPolicy.IsAutoSignalEnabled;
        bool shouldEmit = !command.SuppressSignal && (command.EmitSignal || !string.IsNullOrWhiteSpace(command.SignalDirectory) || autoSignal);
        if (shouldEmit)
        {
            signalPath = await signalWriter.WriteDraftUpdatedSignalAsync(
                new DraftSignalRequest(
                    WorkspacePath: fullWs,
                    Op: "sync",
                    Summary: $"Synced draft from '{target}'.",
                    Source: command.Source ?? "sync",
                    SignalDirectory: command.SignalDirectory ?? signalPolicy.DefaultSignalDirectory ?? fullWs),
                cancellationToken);
        }

        eventBus.PublishDraftUpdated(new DraftUpdatedEvent(
            WorkspacePath: fullWs,
            Op: "sync",
            Summary: $"Synced draft from '{target}'.",
            Source: command.Source ?? "sync",
            SignalPath: signalPath));

        bool agentsExists = workingDirectoryProvider.FileExists(Path.Combine(fullWs, "AGENTS.md"));
        return new GetDraftResponse(fullWs, mergedDraft.ToSnapshot(agentsMdExistsOverride: agentsExists) with { WorkingDirectory = fullWs });
    }

    private static WorkspaceDraft ProjectDocumentToDraft(SessionIrDocument doc, string workspaceDir)
    {
        var components = doc.Components.Select(c => new BlueprintComponent(
            Id: c.Id,
            Kind: string.Equals(c.Kind, "quiz", StringComparison.OrdinalIgnoreCase)
                ? BlueprintComponentKind.Quiz
                : BlueprintComponentKind.Article,
            Title: c.Title,
            OrderedItems: c.Specs.Select(s =>
            {
                BlueprintContentSource content;
                if (!string.IsNullOrWhiteSpace(s.BodyFile))
                    content = new BlueprintContentSource(BlueprintContentMode.BodyFile, Data: s.Data, BodyFile: s.BodyFile);
                else if (s.Data is not null)
                    content = new BlueprintContentSource(BlueprintContentMode.Data, Data: s.Data);
                else
                    content = new BlueprintContentSource(BlueprintContentMode.None);

                return new BlueprintSpecInstance(
                    Id: s.Id,
                    Topic: s.Topic,
                    InstanceNumber: s.InstanceNumber,
                    Subtype: s.Subtype,
                    Content: content,
                    Notes: s.Notes);
            }).ToList())).ToList();

        return WorkspaceDraft.Rehydrate(new WorkspaceDraftSnapshot(
            Title: doc.Title,
            Description: doc.Description,
            WorkingDirectory: workspaceDir,
            Components: components), workingDirectoryOverride: workspaceDir);
    }

    private static void CopyWorkspaceAssetsIfNeeded(string storageDirectory, string fullWs)
    {
        if (string.IsNullOrWhiteSpace(storageDirectory)) return;
        var normStorage = Path.TrimEndingDirectorySeparator(Path.GetFullPath(storageDirectory));
        var normTarget = Path.TrimEndingDirectorySeparator(Path.GetFullPath(fullWs));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(normStorage, normTarget, comparison)) return;

        var srcAssets = Path.Combine(normStorage, "assets");
        if (!Directory.Exists(srcAssets)) return;

        var dstAssets = Path.Combine(normTarget, "assets");
        foreach (var srcFile in Directory.EnumerateFiles(srcAssets, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(srcAssets, srcFile);
            var dstFile = Path.Combine(dstAssets, rel);
            var dstDir = Path.GetDirectoryName(dstFile);
            if (!string.IsNullOrWhiteSpace(dstDir))
                Directory.CreateDirectory(dstDir);
            File.Copy(srcFile, dstFile, overwrite: true);
        }
    }
}
