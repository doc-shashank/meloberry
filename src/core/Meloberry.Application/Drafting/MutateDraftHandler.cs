using Meloberry.Application.Kernel;
using Meloberry.Application.LiveSync;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Drafting;

public sealed record MutateDraftCommand(
    DraftMutation Mutation,
    string? WorkspacePath = null,
    bool EmitSignal = false,
    string? SignalDirectory = null,
    string? Source = null,
    bool SuppressSignal = false);

public sealed record MutateDraftResponse(
    string WorkspacePath,
    string Op,
    string Summary,
    string? TargetComponentId,
    string? TargetSpecId,
    WorkspaceDraftSnapshot Draft,
    string? SignalPath = null);

public sealed class MutateDraftHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IDraftRepository draftRepository,
    IBuildSignalWriter? signalWriter = null,
    IWorkspaceEventBus? eventBus = null,
    ISignalPolicy? signalPolicy = null)
{
    public async Task<Result<MutateDraftResponse>> HandleAsync(MutateDraftCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(command.Mutation);

        var wsRes = DraftValidationHelpers.ResolveExistingWorkspace(workingDirectoryProvider, command.WorkspacePath);
        if (!wsRes.IsSuccess) return wsRes.Error!;
        var fullWs = wsRes.Value;

        var draftRes = await draftRepository.LoadOrCreateDefaultAsync(fullWs, cancellationToken);
        if (!draftRes.IsSuccess) return draftRes.Error!;
        var draft = draftRes.Value;

        var outcomeRes = DraftMutationExecutor.Execute(draft, workingDirectoryProvider, fullWs, command.Mutation);
        if (!outcomeRes.IsSuccess)
            return outcomeRes.Error!;

        var outcome = outcomeRes.Value;
        await draftRepository.SaveAsync(fullWs, draft, cancellationToken);

        var signalPath = await DraftSignalPublisher.PublishAsync(
            signalWriter,
            signalPolicy,
            eventBus,
            fullWs,
            op: outcome.Op,
            summary: outcome.Summary,
            targetComponentId: outcome.TargetComponentId,
            targetSpecId: outcome.TargetSpecId,
            source: command.Source,
            emitSignal: command.EmitSignal,
            suppressSignal: command.SuppressSignal,
            signalDirectory: command.SignalDirectory,
            cancellationToken: cancellationToken);

        bool agentsExists = workingDirectoryProvider.FileExists(Path.Combine(fullWs, "AGENTS.md"));
        var finalSnap = outcome.Draft with { WorkingDirectory = fullWs, AgentsMdExists = agentsExists };
        return new MutateDraftResponse(
            fullWs,
            outcome.Op,
            outcome.Summary,
            outcome.TargetComponentId,
            outcome.TargetSpecId,
            finalSnap,
            signalPath);
    }
}
