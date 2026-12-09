using Meloberry.Application.Analytics;
using Meloberry.Application.Kernel;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Workspaces;

public sealed record ListWorkspacesQuery(string? DirectoryFilter = null, bool IncludeAll = false);

public sealed class ListWorkspacesHandler(
    IWorkspaceRepository repository,
    IWorkingDirectoryProvider workingDirectoryProvider,
    IAnalysisReportStore? reportStore = null)
{
    public async Task<Result<IReadOnlyList<WorkspaceListItem>>> HandleAsync(ListWorkspacesQuery query, CancellationToken cancellationToken = default) =>
        Result<IReadOnlyList<WorkspaceListItem>>.Success(await repository.ListWorkspacesAsync(query.DirectoryFilter, query.IncludeAll, cancellationToken));

    public async Task<Result<IReadOnlyList<DiscoveredWebAppDto>>> DiscoverWebAppsAsync(
        string? directoryFilter = null,
        CancellationToken cancellationToken = default)
    {
        if (reportStore is null)
        {
            return new Error("WebDiscovery.Unavailable", "WebApp discovery store is not configured.", ErrorType.Validation);
        }

        var dir = workingDirectoryProvider.NormalizeDirectoryPath(directoryFilter);
        return await reportStore.DiscoverWebAppsAsync(dir, cancellationToken);
    }
}
