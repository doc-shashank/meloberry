using Meloberry.Application.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Workspaces;

public sealed class WorkspaceEntityLintResolver(
    EntityAddressResolver addressResolver,
    IWorkspaceRepository? workspaceRepository = null) : IWorkspaceEntityLintResolver
{
    public async Task<Result<ResolvedLintEntity>> ResolveEntityAsync(
        string address,
        CancellationToken cancellationToken = default)
    {
        var resolved = await addressResolver.ResolveAsync(address, cancellationToken);
        if (!resolved.IsSuccess)
            return resolved.Error!;

        var e = resolved.Value;
        return new ResolvedLintEntity(
            e.EntityKind,
            e.EntityId,
            e.WorkspaceId,
            e.StorageDirectory,
            e.Session,
            e.Component,
            e.ArticleBlock,
            e.Quiz,
            e.Question);
    }

    public async Task<StudySession?> FindSessionAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        if (workspaceRepository is null)
            return null;

        var lookup = await workspaceRepository.FindSessionAsync(sessionId, cancellationToken);
        return lookup?.Session;
    }
}
