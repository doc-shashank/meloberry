using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Meloberry.Application;
using Meloberry.Application.WebApp;
using Meloberry.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.UnitTests.WebApp;

public sealed class HttpLocalWebHostSecurityTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"mby_http_host_{Guid.NewGuid():N}");

    public HttpLocalWebHostSecurityTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public async Task LocalWebHost_StreamsImmutableAssetsAndRejectsOversizedAnalysisPost()
    {
        var webDir = Path.Combine(_tempDir, "preview_web");
        var appDataDir = Path.Combine(_tempDir, "appdata");
        Directory.CreateDirectory(Path.Combine(webDir, "assets"));
        await File.WriteAllTextAsync(Path.Combine(webDir, "index.html"), "<!doctype html><html><body>ok</body></html>");
        await File.WriteAllBytesAsync(Path.Combine(webDir, "assets", "diag_12345678.png"), [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        var services = new ServiceCollection();
        services.AddApplication();
        services.AddInfrastructure(opts => opts.AppDataDirectory = appDataDir);
        using var provider = services.BuildServiceProvider();

        var localWebHost = provider.GetRequiredService<ILocalWebHost>();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        var startRes = await localWebHost.StartWebAppPreviewAsync(
            webDir,
            exitAfterFirstAnalysis: false,
            onAnalysisCaptured: null,
            cancellationToken: cts.Token);
        Assert.True(startRes.IsSuccess, startRes.Error?.Description);

        await using var handle = startRes.Value;
        using var http = new HttpClient { BaseAddress = handle.BaseUrl };

        var assetResp = await http.GetAsync("/assets/diag_12345678.png", cts.Token);
        Assert.Equal(HttpStatusCode.OK, assetResp.StatusCode);
        Assert.Contains("immutable", assetResp.Headers.CacheControl?.ToString() ?? string.Empty);

        var oversized = "{\"report\":\"" + new string('x', 5 * 1024 * 1024 + 1024) + "\"}";
        var postResp = await http.PostAsync("/api/analysis", new StringContent(oversized, Encoding.UTF8, "application/json"), cts.Token);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, postResp.StatusCode);
    }

    [Fact]
    public async Task R2_1_LocalWebHost_BlocksCrossOriginCsrfAndDnsRebindingHostHeaders()
    {
        var webDir = Path.Combine(_tempDir, "live_csrf_web");
        var appDataDir = Path.Combine(_tempDir, "appdata_csrf");
        Directory.CreateDirectory(webDir);
        await File.WriteAllTextAsync(Path.Combine(webDir, "index.html"), "<!doctype html><html><body>ok</body></html>");

        var services = new ServiceCollection();
        services.AddApplication();
        services.AddInfrastructure(opts => opts.AppDataDirectory = appDataDir);
        using var provider = services.BuildServiceProvider();

        var localWebHost = provider.GetRequiredService<ILocalWebHost>();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        bool captured = false;
        var startRes = await localWebHost.StartWebAppPreviewAsync(
            webDir,
            exitAfterFirstAnalysis: true,
            onAnalysisCaptured: _ => captured = true,
            cancellationToken: cts.Token);
        Assert.True(startRes.IsSuccess, startRes.Error?.Description);

        await using var handle = startRes.Value;
        var baseUri = handle.BaseUrl;

        var validBody = JsonSerializer.Serialize(new
        {
            report = new
            {
                schemaVersion = "1.0",
                workspaceId = "Session_LiveCsrf_1",
                title = "Live CSRF Test",
                startedAtUtc = "2026-12-01T00:00:00Z",
                completedAtUtc = "2026-12-01T00:05:00Z",
                totalDurationMs = 5000,
                summary = new
                {
                    totalSlides = 1,
                    gradedTotal = 1,
                    gradedCorrectFirstTry = 1,
                    gradedCorrectFinal = 1,
                    gradedAccuracyPercent = 100.0,
                    flashcardTotal = 0,
                    flashcardRatings = new { again = 0, hard = 0, good = 0, easy = 0 },
                    articleSlidesViewed = 0
                },
                slides = new object[]
                {
                    new
                    {
                        slideIndex = 0,
                        id = "q_live_1",
                        kind = "mcq",
                        visitedCount = 1,
                        activeTimeSpentMs = 5000,
                        checkAttempts = 1,
                        isCorrect = true,
                        firstTryCorrect = true
                    }
                },
                weakItemIds = Array.Empty<string>()
            },
            markdown = "# test"
        });

        using var http = new HttpClient { BaseAddress = baseUri };

        // 1. DNS rebinding: GET / with foreign Host header -> 403 Forbidden
        using (var rebindReq = new HttpRequestMessage(HttpMethod.Get, "/"))
        {
            rebindReq.Headers.Host = "evil.attacker.example";
            var rebindResp = await http.SendAsync(rebindReq, cts.Token);
            Assert.Equal(HttpStatusCode.Forbidden, rebindResp.StatusCode);
        }

        // 2. CORS simple-request CSRF: POST /api/analysis with Origin: https://evil.example & Content-Type: text/plain
        using (var csrfPlainReq = new HttpRequestMessage(HttpMethod.Post, "/api/analysis"))
        {
            csrfPlainReq.Headers.TryAddWithoutValidation("Origin", "https://evil.example");
            csrfPlainReq.Content = new StringContent(validBody, Encoding.UTF8, "text/plain");
            var csrfPlainResp = await http.SendAsync(csrfPlainReq, cts.Token);
            Assert.True(
                csrfPlainResp.StatusCode is HttpStatusCode.UnsupportedMediaType or HttpStatusCode.Forbidden,
                $"Expected 415 or 403 for cross-origin text/plain CSRF, got {(int)csrfPlainResp.StatusCode}.");
        }

        await Task.Delay(100, cts.Token);
        Assert.False(handle.Completion.IsCompleted, "Cross-origin text/plain CSRF must NOT terminate live analysis server.");
        var reportsDir = Path.Combine(webDir, "reports");
        Assert.False(Directory.Exists(reportsDir) && Directory.EnumerateFiles(reportsDir).Any(), "CSRF request must NOT write files into reports/.");

        // 3. Cross-origin application/json POST -> 403 Forbidden, server stays alive
        using (var csrfJsonReq = new HttpRequestMessage(HttpMethod.Post, "/api/analysis"))
        {
            csrfJsonReq.Headers.TryAddWithoutValidation("Origin", "https://evil.example");
            csrfJsonReq.Content = new StringContent(validBody, Encoding.UTF8, "application/json");
            var csrfJsonResp = await http.SendAsync(csrfJsonReq, cts.Token);
            Assert.Equal(HttpStatusCode.Forbidden, csrfJsonResp.StatusCode);
        }

        await Task.Delay(100, cts.Token);
        Assert.False(handle.Completion.IsCompleted, "Cross-origin JSON POST must NOT terminate live analysis server.");

        // 4. Legitimate same-origin application/json POST -> 200 OK and exits cleanly
        using (var validReq = new HttpRequestMessage(HttpMethod.Post, "/api/analysis"))
        {
            validReq.Headers.TryAddWithoutValidation("Origin", baseUri.GetLeftPart(UriPartial.Authority));
            validReq.Content = new StringContent(validBody, Encoding.UTF8, "application/json");
            validReq.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
            var validResp = await http.SendAsync(validReq, cts.Token);
            Assert.Equal(HttpStatusCode.OK, validResp.StatusCode);
        }

        await handle.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(captured);
    }
}
