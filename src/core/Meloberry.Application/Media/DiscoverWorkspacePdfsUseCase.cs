using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Media;

public sealed record DiscoverWorkspacePdfsQuery(string? Directory = null);

public sealed class DiscoverWorkspacePdfsHandler(IWorkspacePdfDiscoveryService pdfDiscovery)
{
    public Task<Result<IReadOnlyList<DiscoveredWorkspacePdfDto>>> HandleAsync(
        DiscoverWorkspacePdfsQuery query,
        CancellationToken cancellationToken = default) =>
        pdfDiscovery.DiscoverPdfsAsync(query.Directory, cancellationToken);
}
