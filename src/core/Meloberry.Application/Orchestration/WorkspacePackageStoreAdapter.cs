using Meloberry.Application.Packaging;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.ContentSpecs.Ir;

namespace Meloberry.Application.Orchestration;

public sealed class WorkspacePackageStoreAdapter(IWorkspaceRepository workspaceRepository)
    : IPackageWorkspaceStore
{
    public async Task<bool> SessionExistsAsync(string sessionId, CancellationToken cancellationToken = default) =>
        (await workspaceRepository.GetCatalogEntryAsync(sessionId, cancellationToken)) is not null ||
        (await workspaceRepository.FindSessionAsync(sessionId, cancellationToken)) is not null;

    public async Task<string?> GetSessionStorageDirectoryAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        var entry = await workspaceRepository.GetCatalogEntryAsync(sessionId, cancellationToken);
        if (entry is not null)
            return entry.StorageDirectory;
        var found = await workspaceRepository.FindSessionAsync(sessionId, cancellationToken);
        return found?.StorageDirectory;
    }

    public Task CreateSessionAsync(StudySession session, CancellationToken cancellationToken = default) =>
        workspaceRepository.CreateSessionAsync(session, cancellationToken);

    public Task DeleteSessionAsync(string sessionId, CancellationToken cancellationToken = default) =>
        workspaceRepository.DeleteSessionAsync(sessionId, cancellationToken);
}
