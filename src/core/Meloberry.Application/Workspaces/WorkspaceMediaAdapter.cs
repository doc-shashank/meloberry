using Meloberry.Application.Media;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Workspaces;

public sealed class WorkspaceMediaAdapter(EntityAddressResolver addressResolver)
    : IWorkspaceDirectoryResolver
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
}
