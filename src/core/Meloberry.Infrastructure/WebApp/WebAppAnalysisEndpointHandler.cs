using System.Net;
using System.Text.Json;
using Meloberry.Application.WebApp;
using Meloberry.Infrastructure.Kernel;
using Microsoft.Extensions.DependencyInjection;

namespace Meloberry.Infrastructure.WebApp;

internal static class WebAppAnalysisEndpointHandler
{
    private const int MaxAnalysisRequestBodyBytes = 5 * 1024 * 1024;

    public static async Task<bool> HandlePostAsync(
        HttpListenerContext ctx,
        string fullDir,
        IServiceScopeFactory scopeFactory,
        bool exitAfterFirstAnalysis,
        Action<LiveAnalysisCapturedEvent>? onAnalysisCaptured,
        CancellationToken cancellationToken)
    {
        var (tooLarge, body) = await LocalHttpServerLoop.ReadRequestBodyBoundedAsync(
            ctx.Request, MaxAnalysisRequestBodyBytes, cancellationToken);
        if (tooLarge)
        {
            await LocalHttpServerLoop.TryWriteJsonAsync(
                ctx.Response, 413, new { saved = false, error = "Analysis payload exceeds 5 MB limit." }, cancellationToken);
            return false;
        }

        string reportElement;
        string? markdownText = null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                await LocalHttpServerLoop.TryWriteJsonAsync(
                    ctx.Response, 400, new { saved = false, error = "Request body must be a JSON object." }, cancellationToken);
                return false;
            }

            if (!doc.RootElement.TryGetProperty("report", out var rEl) || rEl.ValueKind != JsonValueKind.Object)
            {
                await LocalHttpServerLoop.TryWriteJsonAsync(
                    ctx.Response, 400, new { saved = false, error = "Request body must contain a 'report' JSON object." }, cancellationToken);
                return false;
            }
            reportElement = rEl.GetRawText();
            if (doc.RootElement.TryGetProperty("markdown", out var mEl))
            {
                if (mEl.ValueKind == JsonValueKind.String)
                    markdownText = mEl.GetString();
                else if (mEl.ValueKind != JsonValueKind.Null)
                {
                    await LocalHttpServerLoop.TryWriteJsonAsync(
                        ctx.Response, 400, new { saved = false, error = "Field 'markdown' must be a JSON string." }, cancellationToken);
                    return false;
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            await LocalHttpServerLoop.TryWriteJsonAsync(
                ctx.Response, 400, new { saved = false, error = $"Invalid JSON payload: {ex.Message}" }, cancellationToken);
            return false;
        }

        using var scope = scopeFactory.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IWebAppAnalysisIngestor>();
        var saveRes = await store.SaveReportToWebAppDirectoryAsync(fullDir, reportElement, markdownText, cancellationToken);
        if (!saveRes.IsSuccess)
        {
            await LocalHttpServerLoop.TryWriteJsonAsync(
                ctx.Response, 400, new { saved = false, error = saveRes.Error!.Description }, cancellationToken);
            return false;
        }

        await LocalHttpServerLoop.TryWriteJsonAsync(ctx.Response, 200, new
        {
            saved = true,
            jsonPath = saveRes.Value.JsonPath,
            markdownPath = saveRes.Value.MarkdownPath
        }, cancellationToken);

        onAnalysisCaptured?.Invoke(new LiveAnalysisCapturedEvent(saveRes.Value));
        return exitAfterFirstAnalysis;
    }
}
