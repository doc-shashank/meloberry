using System.Net;
using Meloberry.Application.Kernel;
using Meloberry.Application.WebApp;
using Meloberry.Domain.Kernel;
using Meloberry.Infrastructure.Kernel;
using Microsoft.Extensions.DependencyInjection;

namespace Meloberry.Infrastructure.WebApp;

public sealed class HttpLocalWebHost(
    IServiceScopeFactory scopeFactory) : ILocalWebHost
{
    private static bool IsWebAppImmutableAsset(string relativePath)
    {
        var norm = relativePath.Replace('\\', '/').TrimStart('/');
        return norm.StartsWith("assets/", StringComparison.OrdinalIgnoreCase) ||
               norm.StartsWith("katex/fonts/", StringComparison.OrdinalIgnoreCase) ||
               norm.StartsWith("minisearch/", StringComparison.OrdinalIgnoreCase);
    }

    public Uri ReserveEphemeralPreviewUri() =>
        new($"http://127.0.0.1:{WebHostUtilities.FindFreeLoopbackPort()}/");

    public Task<Result<ILocalWebServerHandle>> StartWebAppPreviewAsync(
        string directoryPath,
        bool exitAfterFirstAnalysis = false,
        Action<LiveAnalysisCapturedEvent>? onAnalysisCaptured = null,
        CancellationToken cancellationToken = default)
    {
        var targetRes = WebAppPreviewTarget.Resolve(directoryPath);
        if (!targetRes.IsSuccess)
            return Task.FromResult(Result<ILocalWebServerHandle>.Failure(targetRes.Error!));

        var fullDir = targetRes.Value.RootDirectory;
        var defaultEntryFile = targetRes.Value.DefaultEntryFile;

        var (listener, prefix) = LocalHttpServerLoop.StartHttpListenerWithRetry();
        var baseUri = new Uri(prefix);
        var listeningPort = baseUri.Port;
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
                        var method = ctx.Request.HttpMethod;
                        if (string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(path, "/api/analysis", StringComparison.OrdinalIgnoreCase))
                        {
                            return await WebAppAnalysisEndpointHandler.HandlePostAsync(
                                ctx, fullDir, scopeFactory, listeningPort, exitAfterFirstAnalysis, onAnalysisCaptured, linkedCts.Token);
                        }

                        if (!string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase))
                        {
                            ctx.Response.Headers["Allow"] = string.Equals(path, "/api/analysis", StringComparison.OrdinalIgnoreCase)
                                ? "POST"
                                : "GET, HEAD";
                            await LocalHttpServerLoop.TryWriteStatusAsync(ctx.Response, 405, linkedCts.Token);
                            return false;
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
                            rel = defaultEntryFile;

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

        ILocalWebServerHandle handle = new LocalHttpServerHandle(baseUri, listener, linkedCts, loopTask);
        return Task.FromResult(Result<ILocalWebServerHandle>.Success(handle));
    }
}
