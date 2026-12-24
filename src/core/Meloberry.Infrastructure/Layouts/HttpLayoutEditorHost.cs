using System.Security.Cryptography;
using Meloberry.Application.Kernel;
using Meloberry.Application.Layouts;
using Meloberry.Domain.Kernel;
using Meloberry.Infrastructure.Kernel;
using Microsoft.Extensions.DependencyInjection;

namespace Meloberry.Infrastructure.Layouts;

public sealed class HttpLayoutEditorHost(
    IServiceScopeFactory scopeFactory,
    ILayoutEditorPageBuilder layoutEditorPageBuilder,
    IHostMetadataProvider metadataProvider) : ILayoutEditorHost
{
    public Uri ReserveEphemeralPreviewUri() =>
        new($"http://127.0.0.1:{WebHostUtilities.FindFreeLoopbackPort()}/");

    public Result<LayoutTargetResolution> ResolveLayoutTarget(string rawTarget) =>
        LayoutEditorHttpRouter.ResolveTarget(rawTarget);

    public Task<Result<ILocalWebServerHandle>> StartLayoutEditorAsync(
        string targetComponent,
        CancellationToken cancellationToken = default)
    {
        var targetRes = ResolveLayoutTarget(targetComponent);
        if (!targetRes.IsSuccess)
            return Task.FromResult(Result<ILocalWebServerHandle>.Failure(targetRes.Error!));

        var initialComponent = targetRes.Value.InitialComponent;
        var toolMeta = metadataProvider.GetMetadata();
        var csrfToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var (listener, prefix) = LocalHttpServerLoop.StartHttpListenerWithRetry();
        var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        var loopTask = Task.Run(async () =>
        {
            using (listener)
            using (linkedCts)
            {
                await LocalHttpServerLoop.RunAsync(
                    listener,
                    linkedCts.Token,
                    ctx => LayoutEditorHttpRouter.HandleRequestAsync(
                        ctx,
                        initialComponent,
                        toolMeta,
                        csrfToken,
                        scopeFactory,
                        layoutEditorPageBuilder,
                        linkedCts.Token));
            }
        }, CancellationToken.None);

        ILocalWebServerHandle handle = new LocalHttpServerHandle(new Uri(prefix), listener, linkedCts, loopTask);
        return Task.FromResult(Result<ILocalWebServerHandle>.Success(handle));
    }
}
