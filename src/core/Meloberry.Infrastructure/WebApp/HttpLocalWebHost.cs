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
               norm.StartsWith("katex/fonts/", StringComparison.OrdinalIgnoreCase);
    }

    public Uri ReserveEphemeralPreviewUri() =>
        new($"http://127.0.0.1:{WebHostUtilities.FindFreeLoopbackPort()}/");

    public Task<Result<ILocalWebServerHandle>> StartWebAppPreviewAsync(
        string directoryPath,
        bool exitAfterFirstAnalysis = false,
        Action<LiveAnalysisCapturedEvent>? onAnalysisCaptured = null,
        CancellationToken cancellationToken = default)
    {
        var fullInput = Path.GetFullPath(directoryPath);
        bool isSingleFile = File.Exists(fullInput) &&
            (fullInput.EndsWith(".html", StringComparison.OrdinalIgnoreCase) ||
             fullInput.EndsWith(".htm", StringComparison.OrdinalIgnoreCase));

        string fullDir;
        string defaultEntryFile;
        if (isSingleFile)
        {
            fullDir = Path.GetDirectoryName(fullInput)!;
            defaultEntryFile = Path.GetFileName(fullInput);
        }
        else
        {
            fullDir = fullInput;
            defaultEntryFile = "index.html";
            if (!Directory.Exists(fullDir) || !File.Exists(Path.Combine(fullDir, "index.html")))
            {
                return Task.FromResult(Result<ILocalWebServerHandle>.Failure(new Error(
                    "Analytics.TargetNotFound",
                    $"WebApp directory '{directoryPath}' does not exist or is missing index.html.",
                    ErrorType.NotFound)));
            }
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

        ILocalWebServerHandle handle = new LocalHttpServerHandle(new Uri(prefix), listener, linkedCts, loopTask);
        return Task.FromResult(Result<ILocalWebServerHandle>.Success(handle));
    }
}
