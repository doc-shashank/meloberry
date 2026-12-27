using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Meloberry.Application.Kernel;

namespace Meloberry.Infrastructure.Kernel;

internal sealed class LocalHttpServerHandle(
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

internal static class LocalHttpServerLoop
{
    private static readonly JsonSerializerOptions JsonOptions = MeloberryJsonOptions.CompactCamelCaseIgnoreNull;

    public static (HttpListener Listener, string Prefix) StartHttpListenerWithRetry()
    {
        HttpListenerException? lastEx = null;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            var prefix = $"http://127.0.0.1:{WebHostUtilities.FindFreeLoopbackPort()}/";
            var listener = new HttpListener();
            listener.Prefixes.Add(prefix);
            try
            {
                listener.Start();
                return (listener, prefix);
            }
            catch (HttpListenerException ex)
            {
                lastEx = ex;
                listener.Close();
            }
        }

        throw lastEx ?? new HttpListenerException(0, "Failed to bind local preview HTTP listener.");
    }

    public static async Task RunAsync(
        HttpListener listener,
        CancellationToken cancellationToken,
        Func<HttpListenerContext, Task<bool>> handleRequestAsync,
        Func<HttpListenerContext, bool>? canRunConcurrently = null,
        int maxConcurrentStaticRequests = 16,
        IKernelDiagnostics? diagnostics = null)
    {
        int listeningPort = ExtractListeningPort(listener);
        using var concurrencyGate = canRunConcurrently is not null
            ? new SemaphoreSlim(Math.Max(1, maxConcurrentStaticRequests), Math.Max(1, maxConcurrentStaticRequests))
            : null;
        var inFlight = canRunConcurrently is not null
            ? new ConcurrentDictionary<Task, byte>()
            : null;

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = await listener.GetContextAsync().WaitAsync(cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException)
                {
                    break;
                }

                if (!IsValidLoopbackHost(ctx.Request, listeningPort))
                {
                    await TryWriteBytesAsync(
                        ctx.Response,
                        403,
                        "text/plain; charset=utf-8",
                        "Forbidden: invalid Host header."u8.ToArray(),
                        cancellationToken);
                    continue;
                }

                if (canRunConcurrently is not null && concurrencyGate is not null && inFlight is not null && canRunConcurrently(ctx))
                {
                    try
                    {
                        await concurrencyGate.WaitAsync(cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        try { ctx.Response.Close(); } catch { }
                        break;
                    }

                    Task? worker = null;
                    worker = Task.Run(async () =>
                    {
                        try
                        {
                            await ExecuteRequestSafelyAsync(ctx, handleRequestAsync, cancellationToken, diagnostics);
                        }
                        finally
                        {
                            concurrencyGate.Release();
                            if (worker is not null)
                                inFlight.TryRemove(worker, out _);
                        }
                    }, CancellationToken.None);

                    inFlight.TryAdd(worker, 0);
                    if (worker.IsCompleted)
                        inFlight.TryRemove(worker, out _);
                    continue;
                }

                if (await ExecuteRequestSafelyAsync(ctx, handleRequestAsync, cancellationToken, diagnostics))
                    break;
            }
        }
        finally
        {
            if (inFlight is { IsEmpty: false })
            {
                try
                {
                    await Task.WhenAll(inFlight.Keys);
                }
                catch
                {
                    // Individual request exceptions are already handled inside ExecuteRequestSafelyAsync.
                }
            }
        }
    }

    public static bool IsValidLoopbackHost(HttpListenerRequest request, int listeningPort)
    {
        var rawHost = request.Headers["Host"] ?? request.UserHostName;
        if (string.IsNullOrWhiteSpace(rawHost))
            return false;

        var trimmed = rawHost.Trim();
        string host;
        string? portPart = null;

        if (trimmed.StartsWith('['))
        {
            int closeBracket = trimmed.IndexOf(']');
            if (closeBracket <= 1)
                return false;
            host = trimmed[1..closeBracket];
            var rest = trimmed[(closeBracket + 1)..];
            if (rest.Length > 0)
            {
                if (rest[0] != ':')
                    return false;
                portPart = rest[1..];
            }
        }
        else
        {
            int colon = trimmed.IndexOf(':');
            if (colon >= 0)
            {
                if (trimmed.IndexOf(':', colon + 1) >= 0)
                    return false;
                host = trimmed[..colon];
                portPart = trimmed[(colon + 1)..];
            }
            else
            {
                host = trimmed;
            }
        }

        if (!IsLoopbackHostName(host))
            return false;

        if (portPart is not null)
        {
            if (!int.TryParse(portPart, out int parsedPort) || parsedPort <= 0 || parsedPort > 65535)
                return false;
            if (listeningPort > 0 && parsedPort != listeningPort)
                return false;
        }

        return true;
    }

    public static bool IsAllowedLoopbackOrigin(string? rawOriginOrReferer, int listeningPort)
    {
        if (string.IsNullOrWhiteSpace(rawOriginOrReferer))
            return false;

        if (!Uri.TryCreate(rawOriginOrReferer.Trim(), UriKind.Absolute, out var uri))
            return false;

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
            return false;

        var host = uri.Host.Trim('[', ']');
        if (!IsLoopbackHostName(host))
            return false;

        if (listeningPort > 0 && uri.Port != listeningPort)
            return false;

        return true;
    }

    private static bool IsLoopbackHostName(string host) =>
        string.Equals(host, "127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(host, "::1", StringComparison.OrdinalIgnoreCase);

    private static int ExtractListeningPort(HttpListener listener)
    {
        foreach (var prefix in listener.Prefixes)
        {
            var normalized = prefix.Replace("://+:", "://127.0.0.1:", StringComparison.Ordinal)
                .Replace("://*:", "://127.0.0.1:", StringComparison.Ordinal);
            if (Uri.TryCreate(normalized, UriKind.Absolute, out var uri) && uri.Port > 0)
                return uri.Port;
        }
        return 0;
    }

    public static bool IsValidCsrfToken(HttpListenerRequest request, string expectedToken)
    {
        var supplied = request.Headers["X-Mby-Editor-Token"];
        if (string.IsNullOrWhiteSpace(supplied))
            return false;

        var expectedBytes = Encoding.UTF8.GetBytes(expectedToken);
        var suppliedBytes = Encoding.UTF8.GetBytes(supplied.Trim());
        return expectedBytes.Length == suppliedBytes.Length &&
               CryptographicOperations.FixedTimeEquals(expectedBytes, suppliedBytes);
    }

    public static async Task<(bool TooLarge, string Body)> ReadRequestBodyBoundedAsync(
        HttpListenerRequest request,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        if (request.ContentLength64 > maxBytes)
            return (true, string.Empty);

        using var ms = new MemoryStream();
        var buffer = new byte[4096];
        int totalRead = 0;
        while (true)
        {
            int read = await request.InputStream.ReadAsync(buffer, cancellationToken);
            if (read <= 0)
                break;

            totalRead += read;
            if (totalRead > maxBytes)
                return (true, string.Empty);

            ms.Write(buffer, 0, read);
        }

        return (false, Encoding.UTF8.GetString(ms.ToArray()));
    }

    public static Task WriteMethodNotAllowedAsync(
        HttpListenerResponse response,
        string allowHeader,
        bool isApi,
        CancellationToken cancellationToken)
    {
        response.AddHeader("Allow", allowHeader);
        return isApi
            ? TryWriteJsonAsync(response, 405, new { error = $"Method not allowed. Allowed: {allowHeader}." }, cancellationToken)
            : TryWriteBytesAsync(response, 405, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes($"Method Not Allowed. Allowed: {allowHeader}"), cancellationToken);
    }

    public static Task TryWriteNoContentAsync(HttpListenerResponse response)
    {
        try
        {
            response.StatusCode = 204;
            response.ContentLength64 = 0;
            response.Close();
        }
        catch (Exception ex) when (ex is HttpListenerException or IOException or ObjectDisposedException)
        {
            // Client disconnected or listener closed.
        }
        return Task.CompletedTask;
    }

    public static Task TryWriteJsonAsync(HttpListenerResponse response, int statusCode, object? payload, CancellationToken cancellationToken)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, JsonOptions));
        return TryWriteBytesAsync(response, statusCode, "application/json; charset=utf-8", bytes, cancellationToken);
    }

    public static Task TryWriteStatusAsync(HttpListenerResponse response, int statusCode, CancellationToken cancellationToken) =>
        TryWriteBytesAsync(response, statusCode, "text/plain; charset=utf-8", [], cancellationToken);

    public static async Task TryWriteBytesAsync(
        HttpListenerResponse response,
        int statusCode,
        string contentType,
        byte[] bytes,
        CancellationToken cancellationToken)
    {
        try
        {
            response.StatusCode = statusCode;
            response.ContentType = contentType;
            response.ContentLength64 = bytes.Length;
            if (bytes.Length > 0)
                await response.OutputStream.WriteAsync(bytes, cancellationToken);
            response.Close();
        }
        catch (Exception ex) when (ex is HttpListenerException or IOException or ObjectDisposedException or OperationCanceledException)
        {
            // Client disconnected or listener closed; avoid crashing the server loop.
        }
    }

    private static async Task<bool> ExecuteRequestSafelyAsync(
        HttpListenerContext ctx,
        Func<HttpListenerContext, Task<bool>> handleRequestAsync,
        CancellationToken cancellationToken,
        IKernelDiagnostics? diagnostics)
    {
        try
        {
            return await handleRequestAsync(ctx);
        }
        catch (Exception ex) when (ex is HttpListenerException or IOException or ObjectDisposedException or OperationCanceledException)
        {
            // Ignore client disconnect or cancellation while handling request.
            return false;
        }
        catch (Exception ex)
        {
            diagnostics?.Record(
                KernelDiagnosticSeverity.Error,
                nameof(LocalHttpServerLoop),
                $"Unhandled exception while serving '{ctx.Request.HttpMethod} {ctx.Request.RawUrl}'.",
                ex);
            await TryWriteJsonAsync(ctx.Response, 500, new { error = ex.Message }, cancellationToken);
            return false;
        }
    }
}
