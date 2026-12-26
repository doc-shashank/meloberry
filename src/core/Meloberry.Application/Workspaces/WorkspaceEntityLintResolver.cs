using Meloberry.Application.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Workspaces;

public sealed class WorkspaceEntityLintResolver(
    EntityAddressResolver addressResolver,
    IWorkspaceRepository workspaceRepository) : IWorkspaceEntityLintResolver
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
        var lookup = await workspaceRepository.FindSessionAsync(sessionId, cancellationToken);
        return lookup?.Session;
    }

    public async Task<bool> IsDraftOnlySessionAsync(string address, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(address))
            return false;

        var baseSessionId = address.Split('#')[0].Trim();
        if (string.IsNullOrWhiteSpace(baseSessionId))
            return false;

        var cat = await workspaceRepository.GetCatalogEntryAsync(baseSessionId, cancellationToken);
        return cat is not null && string.Equals(cat.Status, "Draft", StringComparison.OrdinalIgnoreCase);
    }
}
