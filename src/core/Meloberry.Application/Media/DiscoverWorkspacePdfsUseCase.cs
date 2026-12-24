using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Media;

public sealed record DiscoverWorkspacePdfsQuery(string? Directory = null, string? SessionId = null);

public sealed class DiscoverWorkspacePdfsHandler(IWorkspacePdfDiscoveryService pdfDiscovery)
{
    public Task<Result<IReadOnlyList<DiscoveredWorkspacePdfDto>>> HandleAsync(
        DiscoverWorkspacePdfsQuery query,
        CancellationToken cancellationToken = default) =>
        string.IsNullOrWhiteSpace(query.SessionId)
            ? pdfDiscovery.DiscoverPdfsAsync(query.Directory, cancellationToken)
            : pdfDiscovery.DiscoverPdfsAsync(query.Directory, query.SessionId, cancellationToken);
}
