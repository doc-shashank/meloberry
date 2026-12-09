using Meloberry.Application.Kernel;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Analytics;

public sealed record DiscoverWebAppsQuery(string? DirectoryFilter = null);

public sealed class DiscoverWebAppsHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IAnalysisReportStore? reportStore = null)
{
    public async Task<Result<IReadOnlyList<DiscoveredWebAppDto>>> HandleAsync(
        DiscoverWebAppsQuery query,
        CancellationToken cancellationToken = default)
    {
        if (reportStore is null)
            return new Error("WebDiscovery.Unavailable", "WebApp discovery store is not configured.", ErrorType.Validation);

        var dir = workingDirectoryProvider.NormalizeDirectoryPath(query.DirectoryFilter);
        return await reportStore.DiscoverWebAppsAsync(dir, cancellationToken);
    }

    public Task<Result<IReadOnlyList<DiscoveredWebAppDto>>> DiscoverWebAppsAsync(
        string? directoryFilter = null,
        CancellationToken cancellationToken = default) =>
        HandleAsync(new DiscoverWebAppsQuery(directoryFilter), cancellationToken);
}
