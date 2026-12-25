using System.Text.Json.Serialization;
using Meloberry.Application.Kernel;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Drafting;

public sealed record GetDraftQuery(string? WorkspacePath = null);
public sealed record GetDraftResponse(
    string WorkspacePath,
    WorkspaceDraftSnapshot Draft,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<DraftValidationWarning>? Warnings = null);

public sealed class GetDraftHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IDraftRepository draftRepository)
{
    public async Task<Result<GetDraftResponse>> HandleAsync(GetDraftQuery query, CancellationToken cancellationToken = default)
    {
        var wsRes = DraftValidationHelpers.ResolveExistingWorkspace(workingDirectoryProvider, query.WorkspacePath);
        if (!wsRes.IsSuccess) return wsRes.Error!;
        var fullWs = wsRes.Value;

        var draftRes = await draftRepository.LoadOrCreateDefaultAsync(fullWs, cancellationToken);
        if (!draftRes.IsSuccess) return draftRes.Error!;

        bool agentsExists = workingDirectoryProvider.FileExists(Path.Combine(fullWs, "AGENTS.md"));
        var snapshot = draftRes.Value.ToSnapshot(agentsMdExistsOverride: agentsExists) with { WorkingDirectory = fullWs };
        return new GetDraftResponse(fullWs, snapshot);
    }
}
