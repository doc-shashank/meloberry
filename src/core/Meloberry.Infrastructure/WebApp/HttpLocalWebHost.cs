using System.Net;
using System.Security.Cryptography;
using Meloberry.Application.Kernel;
using Meloberry.Application.Layouts;
using Meloberry.Application.WebApp;
using Meloberry.Domain.Kernel;
using Meloberry.Infrastructure.Kernel;
using Microsoft.Extensions.DependencyInjection;

namespace Meloberry.Infrastructure.WebApp;

public sealed class HttpLocalWebHost(
    IServiceScopeFactory scopeFactory,
    ILayoutEditorPageBuilder layoutEditorPageBuilder,
    IHostMetadataProvider metadataProvider) : ILocalWebHost
{
    private static bool IsWebAppImmutableAsset(string relativePath)
    {
        var norm = relativePath.Replace('\\', '/').TrimStart('/');
        return norm.StartsWith("assets/", StringComparison.OrdinalIgnoreCase) ||
               norm.StartsWith("katex/fonts/", StringComparison.OrdinalIgnoreCase);
    }

    public Uri ReserveEphemeralPreviewUri() =>
        new($"http://127.0.0.1:{WebHostUtilities.FindFreeLoopbackPort()}/");

    public Result<LayoutTargetResolution> ResolveLayoutTarget(string rawTarget) =>
        LayoutEditorHttpRouter.ResolveTarget(rawTarget);

    public Task<Result<ILocalWebServerHandle>> StartWebAppPreviewAsync(
        string directoryPath,
        bool exitAfterFirstAnalysis = false,
        Action<LiveAnalysisCapturedEvent>? onAnalysisCaptured = null,
        CancellationToken cancellationToken = default)
    {
        var fullDir = Path.GetFullPath(directoryPath);
        if (!Directory.Exists(fullDir) || !File.Exists(Path.Combine(fullDir, "index.html")))
        {
            return Task.FromResult(Result<ILocalWebServerHandle>.Failure(new Error(
                "Analysis.TargetNotFound",
                $"WebApp directory '{directoryPath}' does not exist or is missing index.html.",
                ErrorType.NotFound)));
        }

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
                    async ctx =>
                    {
                        var path = ctx.Request.Url?.AbsolutePath ?? "/";
                        if (ctx.Request.HttpMethod == "POST" && string.Equals(path, "/api/analysis", StringComparison.OrdinalIgnoreCase))
                        {
                            return await WebAppAnalysisEndpointHandler.HandlePostAsync(
                                ctx, fullDir, scopeFactory, exitAfterFirstAnalysis, onAnalysisCaptured, linkedCts.Token);
                        }

                        if (!Uri.TryCreate("http://localhost" + path, UriKind.Absolute, out _))
                        {
                            await LocalHttpServerLoop.TryWriteStatusAsync(ctx.Response, 400, linkedCts.Token);
                            return false;
                        }

                        string rel;
                        try
                        {
                            rel = Uri.UnescapeDataString(path.TrimStart('/'));
                        }
                        catch (UriFormatException)
                        {
                            await LocalHttpServerLoop.TryWriteStatusAsync(ctx.Response, 400, linkedCts.Token);
                            return false;
                        }

                        if (string.IsNullOrWhiteSpace(rel))
                            rel = "index.html";

                        try
                        {
                            if (!await WebHostUtilities.TryServeStaticFileAsync(
                                ctx.Response,
                                fullDir,
                                rel,
                                addSvgSandboxHeader: true,
                                linkedCts.Token,
                                isImmutableAsset: IsWebAppImmutableAsset))
                            {
                                await LocalHttpServerLoop.TryWriteStatusAsync(ctx.Response, 404, linkedCts.Token);
                            }
                        }
                        catch (Exception ex) when (ex is HttpListenerException or IOException or ObjectDisposedException or OperationCanceledException)
                        {
                            // Client disconnected or listener closed; avoid crashing the server loop.
                        }
                        return false;
                    },
                    canRunConcurrently: static ctx =>
                        string.Equals(ctx.Request.HttpMethod, "GET", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(ctx.Request.HttpMethod, "HEAD", StringComparison.OrdinalIgnoreCase));
            }
        }, CancellationToken.None);

        ILocalWebServerHandle handle = new HttpLocalWebServerHandle(new Uri(prefix), listener, linkedCts, loopTask);
        return Task.FromResult(Result<ILocalWebServerHandle>.Success(handle));
    }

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

        ILocalWebServerHandle handle = new HttpLocalWebServerHandle(new Uri(prefix), listener, linkedCts, loopTask);
        return Task.FromResult(Result<ILocalWebServerHandle>.Success(handle));
    }

    private sealed class HttpLocalWebServerHandle(
        Uri baseUrl,
        HttpListener listener,
        CancellationTokenSource cts,
        Task completion) : ILocalWebServerHandle
    {
        private int _disposed;

        public Uri BaseUrl { get; } = baseUrl;
        public Task Completion { get; } = completion;

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            try { cts.Cancel(); } catch (ObjectDisposedException) { }
            try { listener.Close(); } catch (ObjectDisposedException) { }
            try { await Completion.ConfigureAwait(false); } catch (OperationCanceledException) { }
        }
    }
}
