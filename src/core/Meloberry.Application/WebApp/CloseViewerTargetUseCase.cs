using Meloberry.Domain.Kernel;

namespace Meloberry.Application.WebApp;

public sealed class CloseViewerTargetHandler(IViewerSessionManager viewerSessionManager)
{
    public async Task<Result<bool>> HandleAsync(CancellationToken cancellationToken = default) =>
        await viewerSessionManager.CloseAsync(cancellationToken);
}
