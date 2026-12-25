using Meloberry.Application.Kernel;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Drafting;

public sealed record MutateDraftCommand(
    DraftMutation Mutation,
    string? WorkspacePath = null);

public sealed record MutateDraftResponse(
    string WorkspacePath,
    string Op,
    string Summary,
    string? TargetComponentId,
    string? TargetSpecId,
    WorkspaceDraftSnapshot Draft);

public sealed class MutateDraftHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IDraftRepository draftRepository)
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

        bool agentsExists = workingDirectoryProvider.FileExists(Path.Combine(fullWs, "AGENTS.md"));
        var finalSnap = outcome.Draft with { WorkingDirectory = fullWs, AgentsMdExists = agentsExists };
        return new MutateDraftResponse(
            fullWs,
            outcome.Op,
            outcome.Summary,
            outcome.TargetComponentId,
            outcome.TargetSpecId,
            finalSnap);
    }
}
