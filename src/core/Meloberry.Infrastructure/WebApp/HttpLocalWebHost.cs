using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Meloberry.Application.Kernel;
using Meloberry.Application.Layouts;
using Meloberry.Application.WebApp;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Layouts;
using Meloberry.Infrastructure.Kernel;
using Microsoft.Extensions.DependencyInjection;

namespace Meloberry.Infrastructure.WebApp;

public sealed class HttpLocalWebHost(
    IServiceScopeFactory scopeFactory,
    ILayoutEditorPageBuilder layoutEditorPageBuilder,
    IHostMetadataProvider metadataProvider) : ILocalWebHost
{
    private const int MaxLayoutRequestBodyBytes = 64 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = MeloberryJsonOptions.CompactCamelCaseIgnoreNull;

    public Uri ReserveEphemeralPreviewUri() =>
        new($"http://127.0.0.1:{WebHostUtilities.FindFreeLoopbackPort()}/");

    public Result<LayoutTargetResolution> ResolveLayoutTarget(string rawTarget)
    {
        if (!TryResolveComponentTarget(rawTarget, out var initialComponent, out var defaultProfile))
        {
            return new Error(
                "Layout.InvalidTargetType",
                $"Invalid target '{rawTarget}'. Use one of the 19 content specs ('text', 'image', 'callout', 'table', 'diagram-explore', 'reveal', 'link', 'mcq', 'flashcard', 'fill-blank', 'assertion-reason', 'spot-error', 'diff', 'mechanism', 'relabel', 'classify', 'match', 'numeric', 'case') or base profiles ('article', 'mcq', 'flashcard').",
                ErrorType.Validation);
        }

        return new LayoutTargetResolution(initialComponent, defaultProfile);
    }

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

        var (listener, prefix) = StartHttpListenerWithRetry();
        var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        var loopTask = Task.Run(async () =>
        {
            using (listener)
            using (linkedCts)
            {
                await RunHttpServerLoopAsync(
                    listener,
                    linkedCts.Token,
                    async ctx =>
                    {
                        var path = ctx.Request.Url?.AbsolutePath ?? "/";
                        if (ctx.Request.HttpMethod == "POST" && string.Equals(path, "/api/analysis", StringComparison.OrdinalIgnoreCase))
                        {
                            return await HandleAnalysisPostAsync(ctx, fullDir, exitAfterFirstAnalysis, onAnalysisCaptured, linkedCts.Token);
                        }

                        if (!Uri.TryCreate("http://localhost" + path, UriKind.Absolute, out _))
                        {
                            await TryWriteStatusAsync(ctx.Response, 400, linkedCts.Token);
                            return false;
                        }

                        string rel;
                        try
                        {
                            rel = Uri.UnescapeDataString(path.TrimStart('/'));
                        }
                        catch (UriFormatException)
                        {
                            await TryWriteStatusAsync(ctx.Response, 400, linkedCts.Token);
                            return false;
                        }

                        if (string.IsNullOrWhiteSpace(rel))
                            rel = "index.html";

                        try
                        {
                            if (!await WebHostUtilities.TryServeStaticFileAsync(ctx.Response, fullDir, rel, addSvgSandboxHeader: true, linkedCts.Token))
                                await TryWriteStatusAsync(ctx.Response, 404, linkedCts.Token);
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
        var defaultProfile = targetRes.Value.DefaultProfile;
        var toolMeta = metadataProvider.GetMetadata();
        var csrfToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var (listener, prefix) = StartHttpListenerWithRetry();
        var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        var loopTask = Task.Run(async () =>
        {
            using (listener)
            using (linkedCts)
            {
                await RunHttpServerLoopAsync(listener, linkedCts.Token, async ctx =>
                {
                    var path = ctx.Request.Url?.AbsolutePath ?? "/";
                    var method = ctx.Request.HttpMethod;

                    if (string.Equals(path, "/", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(path, "/index.html", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase))
                        {
                            await WriteMethodNotAllowedAsync(ctx.Response, "GET", isApi: false, linkedCts.Token);
                            return false;
                        }

                        ctx.Response.AddHeader("Cache-Control", "no-store");
                        var html = layoutEditorPageBuilder.BuildHtml(initialComponent, toolMeta, csrfToken);
                        await TryWriteBytesAsync(ctx.Response, 200, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(html), linkedCts.Token);
                        return false;
                    }

                    if (string.Equals(path, "/favicon.ico", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase))
                        {
                            await WriteMethodNotAllowedAsync(ctx.Response, "GET, HEAD", isApi: false, linkedCts.Token);
                            return false;
                        }

                        await TryWriteNoContentAsync(ctx.Response);
                        return false;
                    }

                    if (string.Equals(path, "/api/layout", StringComparison.OrdinalIgnoreCase))
                    {
                        if (string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase))
                        {
                            using var scope = scopeFactory.CreateScope();
                            var handler = scope.ServiceProvider.GetRequiredService<GetLayoutBoundsHandler>();
                            var res = await handler.HandleAsync(new GetLayoutBoundsQuery(null, IncludeAllSpecs: true), linkedCts.Token);
                            if (!res.IsSuccess)
                            {
                                await TryWriteJsonAsync(ctx.Response, 400, res.Error, linkedCts.Token);
                                return false;
                            }

                            var grouped = res.Value.Properties
                                .GroupBy(p => p.TargetType, StringComparer.OrdinalIgnoreCase)
                                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

                            await TryWriteJsonAsync(ctx.Response, 200, new { tool = toolMeta, initialComponent, profiles = grouped }, linkedCts.Token);
                            return false;
                        }

                        if (string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase))
                        {
                            if (!IsValidCsrfToken(ctx.Request, csrfToken))
                            {
                                await TryWriteJsonAsync(ctx.Response, 403, new { saved = false, errors = new[] { "Invalid or missing editor CSRF token." } }, linkedCts.Token);
                                return false;
                            }

                            await HandleLayoutSaveAsync(ctx, defaultProfile, linkedCts.Token);
                            return false;
                        }

                        await WriteMethodNotAllowedAsync(ctx.Response, "GET, POST", isApi: true, linkedCts.Token);
                        return false;
                    }

                    if (string.Equals(path, "/api/layout/reset", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase))
                        {
                            await WriteMethodNotAllowedAsync(ctx.Response, "POST", isApi: true, linkedCts.Token);
                            return false;
                        }

                        if (!IsValidCsrfToken(ctx.Request, csrfToken))
                        {
                            await TryWriteJsonAsync(ctx.Response, 403, new { reset = false, errors = new[] { "Invalid or missing editor CSRF token." } }, linkedCts.Token);
                            return false;
                        }

                        await HandleLayoutResetAsync(ctx, linkedCts.Token);
                        return false;
                    }

                    if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
                    {
                        await TryWriteJsonAsync(ctx.Response, 404, new { error = $"Endpoint '{path}' not found." }, linkedCts.Token);
                        return false;
                    }

                    await TryWriteBytesAsync(ctx.Response, 404, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Not Found"), linkedCts.Token);
                    return false;
                });
            }
        }, CancellationToken.None);

        ILocalWebServerHandle handle = new HttpLocalWebServerHandle(new Uri(prefix), listener, linkedCts, loopTask);
        return Task.FromResult(Result<ILocalWebServerHandle>.Success(handle));
    }

    private async Task<bool> HandleAnalysisPostAsync(
        HttpListenerContext ctx,
        string fullDir,
        bool exitAfterFirstAnalysis,
        Action<LiveAnalysisCapturedEvent>? onAnalysisCaptured,
        CancellationToken cancellationToken)
    {
        const int MaxAnalysisRequestBodyBytes = 5 * 1024 * 1024;
        var (tooLarge, body) = await ReadRequestBodyBoundedAsync(ctx.Request, MaxAnalysisRequestBodyBytes, cancellationToken);
        if (tooLarge)
        {
            await TryWriteJsonAsync(ctx.Response, 413, new { saved = false, error = "Analysis payload exceeds 5 MB limit." }, cancellationToken);
            return false;
        }

        string reportElement;
        string? markdownText = null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                await TryWriteJsonAsync(ctx.Response, 400, new { saved = false, error = "Request body must be a JSON object." }, cancellationToken);
                return false;
            }

            reportElement = doc.RootElement.TryGetProperty("report", out var rEl) ? rEl.GetRawText() : body;
            if (doc.RootElement.TryGetProperty("markdown", out var mEl))
            {
                if (mEl.ValueKind == JsonValueKind.String)
                    markdownText = mEl.GetString();
                else if (mEl.ValueKind != JsonValueKind.Null)
                {
                    await TryWriteJsonAsync(ctx.Response, 400, new { saved = false, error = "Field 'markdown' must be a JSON string." }, cancellationToken);
                    return false;
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            await TryWriteJsonAsync(ctx.Response, 400, new { saved = false, error = $"Invalid JSON payload: {ex.Message}" }, cancellationToken);
            return false;
        }

        using var scope = scopeFactory.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IWebAppAnalysisIngestor>();
        var saveRes = await store.SaveReportToWebAppDirectoryAsync(fullDir, reportElement, markdownText, cancellationToken);
        if (!saveRes.IsSuccess)
        {
            await TryWriteJsonAsync(ctx.Response, 400, new { saved = false, error = saveRes.Error!.Description }, cancellationToken);
            return false;
        }

        await TryWriteJsonAsync(ctx.Response, 200, new
        {
            saved = true,
            jsonPath = saveRes.Value.JsonPath,
            markdownPath = saveRes.Value.MarkdownPath
        }, cancellationToken);

        onAnalysisCaptured?.Invoke(new LiveAnalysisCapturedEvent(saveRes.Value));
        return exitAfterFirstAnalysis;
    }

    private async Task HandleLayoutSaveAsync(HttpListenerContext ctx, string defaultProfile, CancellationToken cancellationToken)
    {
        var (tooLarge, body) = await ReadRequestBodyBoundedAsync(ctx.Request, MaxLayoutRequestBodyBytes, cancellationToken);
        if (tooLarge)
        {
            await TryWriteJsonAsync(ctx.Response, 413, new { saved = false, errors = new[] { "Request body exceeds 64 KB limit." } }, cancellationToken);
            return;
        }

        if (string.IsNullOrWhiteSpace(body))
        {
            await TryWriteJsonAsync(ctx.Response, 400, new { saved = false, errors = new[] { "Request body must be a non-empty JSON object." } }, cancellationToken);
            return;
        }

        var errors = new List<string>();
        var parsedProfiles = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                errors.Add("Request body must be a JSON object.");
            }
            else if (root.TryGetProperty("profiles", out var profilesEl))
            {
                if (profilesEl.ValueKind != JsonValueKind.Object)
                {
                    errors.Add("Field 'profiles' must be a JSON object.");
                }
                else
                {
                    foreach (var profileProp in profilesEl.EnumerateObject())
                    {
                        if (profileProp.Value.ValueKind != JsonValueKind.Object)
                        {
                            errors.Add($"Profile '{profileProp.Name}' must be a JSON object.");
                            continue;
                        }

                        var propMap = ExtractScalarPropertyMap(profileProp.Name, profileProp.Value, errors);
                        if (propMap.Count == 0 && errors.Count == 0)
                            errors.Add($"Profile '{profileProp.Name}' must contain at least one property update.");
                        else
                            parsedProfiles[profileProp.Name] = propMap;
                    }

                    if (parsedProfiles.Count == 0 && errors.Count == 0)
                        errors.Add("Field 'profiles' must contain at least one profile update.");
                }
            }
            else if (root.TryGetProperty("targetType", out var targetEl) || root.TryGetProperty("values", out _))
            {
                if (targetEl.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(targetEl.GetString()))
                {
                    errors.Add("Field 'targetType' must be a non-empty string.");
                }
                else if (!root.TryGetProperty("values", out var valuesEl) || valuesEl.ValueKind != JsonValueKind.Object)
                {
                    errors.Add("Field 'values' must be a JSON object.");
                }
                else
                {
                    var targetName = targetEl.GetString()!;
                    var propMap = ExtractScalarPropertyMap(targetName, valuesEl, errors);
                    if (propMap.Count == 0 && errors.Count == 0)
                        errors.Add("Field 'values' must contain at least one property update.");
                    else
                        parsedProfiles[targetName] = propMap;
                }
            }
            else
            {
                var propMap = ExtractScalarPropertyMap(defaultProfile, root, errors);
                if (propMap.Count == 0 && errors.Count == 0)
                    errors.Add("Request object must contain at least one property update.");
                else
                    parsedProfiles[defaultProfile] = propMap;
            }
        }
        catch (JsonException ex)
        {
            errors.Add($"Invalid JSON payload: {ex.Message}");
        }

        if (errors.Count > 0)
        {
            await TryWriteJsonAsync(ctx.Response, 400, new { saved = false, errors }, cancellationToken);
            return;
        }

        using var scope = scopeFactory.CreateScope();
        var saveHandler = scope.ServiceProvider.GetRequiredService<SaveLayoutProfilesHandler>();
        var saveRes = await saveHandler.HandleAsync(new SaveLayoutProfilesCommand(parsedProfiles), cancellationToken);
        if (!saveRes.IsSuccess)
        {
            await TryWriteJsonAsync(ctx.Response, 400, new { saved = false, errors = new[] { saveRes.Error!.Description } }, cancellationToken);
            return;
        }

        if (!saveRes.Value.Saved)
        {
            await TryWriteJsonAsync(ctx.Response, 400, new { saved = false, errors = saveRes.Value.Errors }, cancellationToken);
            return;
        }

        await TryWriteJsonAsync(ctx.Response, 200, new
        {
            saved = true,
            updatedTargets = saveRes.Value.UpdatedTargets,
            errors = Array.Empty<string>()
        }, cancellationToken);
    }

    private static Dictionary<string, string> ExtractScalarPropertyMap(string targetLabel, JsonElement objEl, List<string> errors)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var prop in objEl.EnumerateObject())
        {
            if (prop.Value.ValueKind == JsonValueKind.String)
                map[prop.Name] = prop.Value.GetString() ?? string.Empty;
            else if (prop.Value.ValueKind == JsonValueKind.Number)
                map[prop.Name] = prop.Value.GetRawText();
            else if (prop.Value.ValueKind == JsonValueKind.True)
                map[prop.Name] = "true";
            else if (prop.Value.ValueKind == JsonValueKind.False)
                map[prop.Name] = "false";
            else
                errors.Add($"{targetLabel}.{prop.Name}: Value must be a string, number, or boolean.");
        }
        return map;
    }

    private async Task HandleLayoutResetAsync(HttpListenerContext ctx, CancellationToken cancellationToken)
    {
        var (tooLarge, body) = await ReadRequestBodyBoundedAsync(ctx.Request, MaxLayoutRequestBodyBytes, cancellationToken);
        if (tooLarge)
        {
            await TryWriteJsonAsync(ctx.Response, 413, new { reset = false, errors = new[] { "Request body exceeds 64 KB limit." } }, cancellationToken);
            return;
        }

        var targetsToReset = new List<string>();
        List<string>? keysToReset = null;

        if (!string.IsNullOrWhiteSpace(body))
        {
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    await TryWriteJsonAsync(ctx.Response, 400, new { reset = false, errors = new[] { "Request body must be a JSON object." } }, cancellationToken);
                    return;
                }

                if (doc.RootElement.TryGetProperty("targetType", out var tEl))
                {
                    if (tEl.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(tEl.GetString()))
                    {
                        await TryWriteJsonAsync(ctx.Response, 400, new { reset = false, errors = new[] { $"Field 'targetType' must be a non-empty valid target string ({string.Join(", ", LayoutBoundsCatalog.AllValidTargets)})." } }, cancellationToken);
                        return;
                    }

                    var tVal = tEl.GetString()!.Trim();
                    if (!LayoutBoundsCatalog.IsValidTargetType(tVal))
                    {
                        await TryWriteJsonAsync(ctx.Response, 400, new { reset = false, errors = new[] { $"Invalid layout target type '{tVal}'." } }, cancellationToken);
                        return;
                    }

                    targetsToReset.Add(tVal.ToLowerInvariant());
                }

                if (doc.RootElement.TryGetProperty("keys", out var kEl))
                {
                    if (kEl.ValueKind != JsonValueKind.Array)
                    {
                        await TryWriteJsonAsync(ctx.Response, 400, new { reset = false, errors = new[] { "Field 'keys' must be a non-empty array of property names." } }, cancellationToken);
                        return;
                    }

                    var parsedKeys = new List<string>();
                    foreach (var item in kEl.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item.GetString()))
                        {
                            await TryWriteJsonAsync(ctx.Response, 400, new { reset = false, errors = new[] { "Every entry in 'keys' must be a non-empty property name string." } }, cancellationToken);
                            return;
                        }

                        parsedKeys.Add(item.GetString()!.Trim());
                    }

                    if (parsedKeys.Count == 0)
                    {
                        await TryWriteJsonAsync(ctx.Response, 400, new { reset = false, errors = new[] { "Field 'keys' must contain at least one property name, or omit 'keys' to reset the whole profile." } }, cancellationToken);
                        return;
                    }

                    keysToReset = parsedKeys;
                }
            }
            catch (JsonException ex)
            {
                await TryWriteJsonAsync(ctx.Response, 400, new { reset = false, errors = new[] { $"Invalid JSON payload: {ex.Message}" } }, cancellationToken);
                return;
            }
        }

        if (targetsToReset.Count == 0)
            targetsToReset.AddRange(LayoutBoundsCatalog.AllValidTargets);

        var preErrors = new List<string>();
        if (keysToReset is not null)
        {
            foreach (var target in targetsToReset)
            {
                foreach (var key in keysToReset)
                {
                    if (!LayoutBoundsCatalog.IsValidPropertyForTarget(target, key))
                        preErrors.Add($"Layout property '{key}' is not valid for target '{target}'.");
                }
            }
        }

        if (preErrors.Count > 0)
        {
            await TryWriteJsonAsync(ctx.Response, 400, new { reset = false, errors = preErrors }, cancellationToken);
            return;
        }

        using var scope = scopeFactory.CreateScope();
        var resetHandler = scope.ServiceProvider.GetRequiredService<ResetLayoutProfileHandler>();
        var errors = new List<string>();

        foreach (var target in targetsToReset)
        {
            var r = await resetHandler.HandleAsync(new ResetLayoutProfileCommand(target, keysToReset), cancellationToken);
            if (!r.IsSuccess)
                errors.Add(r.Error!.Description);
        }

        await TryWriteJsonAsync(ctx.Response, errors.Count == 0 ? 200 : 400, new { reset = errors.Count == 0, errors }, cancellationToken);
    }

    private static async Task RunHttpServerLoopAsync(
        HttpListener listener,
        CancellationToken cancellationToken,
        Func<HttpListenerContext, Task<bool>> handleRequestAsync,
        Func<HttpListenerContext, bool>? canRunConcurrently = null,
        int maxConcurrentStaticRequests = 16)
    {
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
                            await ExecuteRequestSafelyAsync(ctx, handleRequestAsync, cancellationToken);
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

                if (await ExecuteRequestSafelyAsync(ctx, handleRequestAsync, cancellationToken))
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

    private static async Task<bool> ExecuteRequestSafelyAsync(
        HttpListenerContext ctx,
        Func<HttpListenerContext, Task<bool>> handleRequestAsync,
        CancellationToken cancellationToken)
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
            await TryWriteJsonAsync(ctx.Response, 500, new { error = ex.Message }, cancellationToken);
            return false;
        }
    }

    private static (HttpListener Listener, string Prefix) StartHttpListenerWithRetry()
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

    private static bool IsValidCsrfToken(HttpListenerRequest request, string expectedToken)
    {
        var supplied = request.Headers["X-Mby-Editor-Token"];
        if (string.IsNullOrWhiteSpace(supplied))
            return false;

        var expectedBytes = Encoding.UTF8.GetBytes(expectedToken);
        var suppliedBytes = Encoding.UTF8.GetBytes(supplied.Trim());
        return expectedBytes.Length == suppliedBytes.Length &&
               CryptographicOperations.FixedTimeEquals(expectedBytes, suppliedBytes);
    }

    private static async Task<(bool TooLarge, string Body)> ReadRequestBodyBoundedAsync(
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

    private static Task WriteMethodNotAllowedAsync(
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

    private static Task TryWriteNoContentAsync(HttpListenerResponse response)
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

    private static Task TryWriteJsonAsync(HttpListenerResponse response, int statusCode, object? payload, CancellationToken cancellationToken)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, JsonOptions));
        return TryWriteBytesAsync(response, statusCode, "application/json; charset=utf-8", bytes, cancellationToken);
    }

    private static async Task TryWriteStatusAsync(HttpListenerResponse response, int statusCode, CancellationToken cancellationToken)
    {
        await TryWriteBytesAsync(response, statusCode, "text/plain; charset=utf-8", [], cancellationToken);
    }

    private static async Task TryWriteBytesAsync(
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

    private static bool TryResolveComponentTarget(string rawTarget, out string initialComponent, out string defaultProfile)
    {
        var normalized = rawTarget.Trim().ToLowerInvariant();
        if (LayoutBoundsCatalog.AllSpecTargets.Contains(normalized, StringComparer.OrdinalIgnoreCase))
        {
            initialComponent = normalized;
            defaultProfile = normalized;
            return true;
        }

        switch (normalized)
        {
            case "article":
            case "article-text":
                initialComponent = "text";
                defaultProfile = "text";
                return true;
            case "mcq-question":
            case "mcq-options":
                initialComponent = "mcq";
                defaultProfile = "mcq";
                return true;
            default:
                initialComponent = string.Empty;
                defaultProfile = string.Empty;
                return false;
        }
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
