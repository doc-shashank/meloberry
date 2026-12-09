using Meloberry.Application.Media;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Workspaces;

public sealed class WorkspaceMediaAdapter(EntityAddressResolver addressResolver)
    : IWorkspaceDirectoryResolver, IWorkspaceAssetReferenceQuery
{
    public async Task<Result<ResolvedMediaWorkspace>> ResolveWorkspaceAsync(
        string workspaceAddress,
        CancellationToken cancellationToken = default)
    {
        var resolved = await addressResolver.ResolveAsync(workspaceAddress, cancellationToken);
        if (!resolved.IsSuccess) return resolved.Error!;
        if (resolved.Value.EntityKind is not ("session" or "quiz"))
            return new Error("Asset.InvalidWorkspace", $"Address '{workspaceAddress}' must target a Session_* or Set_* workspace.", ErrorType.Validation);

        return new ResolvedMediaWorkspace(resolved.Value.WorkspaceId, resolved.Value.StorageDirectory);
    }

    public async Task<Result<ResolvedMediaWorkspaceAssets>> ResolveReferencedAssetsAsync(
        string workspaceAddress,
        CancellationToken cancellationToken = default)
    {
        var resolved = await addressResolver.ResolveAsync(workspaceAddress, cancellationToken);
        if (!resolved.IsSuccess) return resolved.Error!;
        var entity = resolved.Value;
        if (entity.EntityKind is not ("session" or "quiz"))
            return new Error("Asset.InvalidWorkspace", $"Address '{workspaceAddress}' must target a Session_* or Set_* workspace.", ErrorType.Validation);

        var raw = entity.Session is not null
            ? WorkspaceAssetCollector.CollectSessionAssets(entity.Session)
            : WorkspaceAssetCollector.CollectQuizAssets(entity.Quiz!);
        var referenced = raw.Select(p => p.Replace('\\', '/').Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);

        return new ResolvedMediaWorkspaceAssets(entity.WorkspaceId, entity.StorageDirectory, referenced);
    }
}
