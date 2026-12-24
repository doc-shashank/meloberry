using Meloberry.Application.Kernel;
using Meloberry.Application.LiveSync;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Drafting;

public sealed record ReplaceDraftCommand(
    string? WorkspacePath = null,
    string? InputFilePath = null,
    string? InlineJson = null,
    bool EmitSignal = false,
    string? SignalDirectory = null,
    string? Source = null,
    bool SuppressSignal = false);

public sealed class ReplaceDraftHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IDraftRepository draftRepository,
    IBuildSignalWriter? signalWriter = null,
    IWorkspaceEventBus? eventBus = null,
    ISignalPolicy? signalPolicy = null)
{
    public async Task<Result<GetDraftResponse>> HandleAsync(ReplaceDraftCommand command, CancellationToken cancellationToken = default)
    {
        var wsRes = DraftValidationHelpers.ResolveExistingWorkspace(workingDirectoryProvider, command.WorkspacePath);
        if (!wsRes.IsSuccess) return wsRes.Error!;
        var fullWs = wsRes.Value;

        var rawRes = await JsonInputLoader.ReadInlineOrWorkspaceFileAsync(
            workingDirectoryProvider,
            command.InlineJson,
            command.InputFilePath,
            entityLabel: "Draft JSON",
            missingInputErrorCode: "Draft.InvalidInput",
            missingInputMessage: "Provide a draft JSON file path or '-' for stdin.",
            cancellationToken: cancellationToken);
        if (!rawRes.IsSuccess) return rawRes.Error!;

        var parsedRes = JsonInputLoader.Deserialize<WorkspaceDraftSnapshot>(
            rawRes.Value,
            DraftValidationHelpers.JsonOptions,
            entityLabel: "Draft",
            emptyErrorCode: "Draft.InvalidDraft",
            nullErrorCode: "Draft.InvalidDraft");
        if (!parsedRes.IsSuccess) return parsedRes.Error!;

        var normalizedRes = DraftValidationHelpers.NormalizeSnapshotFilePaths(
            workingDirectoryProvider, fullWs, parsedRes.Value, requireExists: false);
        if (!normalizedRes.IsSuccess) return normalizedRes.Error!;

        var draft = WorkspaceDraft.Rehydrate(normalizedRes.Value, workingDirectoryOverride: fullWs);
        await draftRepository.SaveAsync(fullWs, draft, cancellationToken);

        await DraftSignalPublisher.PublishAsync(
            signalWriter,
            signalPolicy,
            eventBus,
            fullWs,
            op: "replace",
            summary: "Replaced workspace draft.",
            source: command.Source,
            emitSignal: command.EmitSignal,
            suppressSignal: command.SuppressSignal,
            signalDirectory: command.SignalDirectory,
            cancellationToken: cancellationToken);

        bool agentsExists = workingDirectoryProvider.FileExists(Path.Combine(fullWs, "AGENTS.md"));
        return new GetDraftResponse(fullWs, draft.ToSnapshot(agentsMdExistsOverride: agentsExists) with { WorkingDirectory = fullWs });
    }
}
