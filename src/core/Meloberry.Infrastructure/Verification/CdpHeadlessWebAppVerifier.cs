using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Meloberry.Application.Kernel;
using Meloberry.Application.Verification;
using Meloberry.Domain.Kernel;
using Meloberry.Infrastructure.Kernel;

namespace Meloberry.Infrastructure.Verification;

public sealed class CdpHeadlessWebAppVerifier(IKernelDiagnostics? diagnostics = null) : IHeadlessWebAppVerifier
{
    private static readonly JsonSerializerOptions ReportJsonOptions = MeloberryJsonOptions.IndentedCamelCase;
    private readonly StaticBundleValidator _staticValidator = new();
    private readonly CdpInspectionSession _cdpSession = new();

    public async Task<Result<WebAppVerificationReport>> VerifyAsync(
        string webDirectory,
        bool staticOnly = false,
        int timeoutSeconds = 30,
        CancellationToken cancellationToken = default)
    {
        var fullInput = Path.GetFullPath(webDirectory.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        bool isSingleFile = File.Exists(fullInput) &&
            (fullInput.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || fullInput.EndsWith(".htm", StringComparison.OrdinalIgnoreCase));

        string fullDir;
        string indexPath;
        string entryFileName;
        if (isSingleFile)
        {
            fullDir = Path.GetDirectoryName(fullInput)!;
            indexPath = fullInput;
            entryFileName = Path.GetFileName(fullInput);
        }
        else
        {
            fullDir = fullInput;
            indexPath = Path.Combine(fullDir, "index.html");
            entryFileName = "index.html";
            if (!Directory.Exists(fullDir) || !File.Exists(indexPath))
            {
                return new Error(
                    "Verify.TargetNotFound",
                    $"WebApp directory '{webDirectory}' does not exist or is missing index.html.",
                    ErrorType.NotFound);
            }
        }

        var consoleErrors = new List<string>();
        var brokenAssets = new List<string>();
        var overflowIssues = new List<string>();
        var katexErrors = new List<string>();

        // 1. Always run fast static bundle checks first
        var staticRes = await _staticValidator.ValidateAsync(fullDir, indexPath, isSingleFile, brokenAssets, consoleErrors, cancellationToken);
        int slidesChecked = staticRes.SlideCount;
        int imagesChecked = staticRes.ImageCount;

        if (staticOnly)
        {
            bool passedStatic = brokenAssets.Count == 0 && consoleErrors.Count == 0;
            var targetLabel = isSingleFile ? indexPath : fullDir;
            var preliminaryStatic = new WebAppVerificationReport(
                passedStatic, targetLabel, "static-verifier", slidesChecked, imagesChecked,
                consoleErrors, brokenAssets, overflowIssues, katexErrors, null);
            var reportFilePath = isSingleFile
                ? null
                : await TryWriteReportFileAsync(fullDir, preliminaryStatic, cancellationToken);
            return preliminaryStatic with { ReportPath = reportFilePath };
        }

        // 2. Locate Chromium / Edge binary for headless CDP verification
        var browserPath = BrowserExecutableLocator.ResolveBrowserExecutable(out var explicitBrowserError);
        if (string.IsNullOrWhiteSpace(browserPath))
        {
            return new Error(
                "Verify.BrowserNotFound",
                explicitBrowserError ?? "Could not locate Microsoft Edge or Google Chrome for headless verification.",
                ErrorType.NotFound,
                Hint: "Set MBY_BROWSER_PATH to a valid msedge.exe/chrome.exe path, unset it, or pass --static-only.");
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 5, 180)));
        var ct = timeoutCts.Token;

        var (staticPort, cdpPort) = WebHostUtilities.FindFreeLoopbackPortPair();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{staticPort}/");
        try
        {
            listener.Start();
        }
        catch (Exception ex)
        {
            return new Error("Verify.ServerStartFailed", $"Failed to start ephemeral verification server: {ex.Message}", ErrorType.Failure);
        }

        var httpFailures = new ConcurrentQueue<string>();
        using var serverCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var normalizedRoot = Path.GetFullPath(fullDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var serverTask = LocalHttpServerLoop.RunAsync(
            listener,
            serverCts.Token,
            ctx => HandleStaticRequestAsync(ctx, normalizedRoot, httpFailures, serverCts.Token),
            canRunConcurrently: _ => true,
            maxConcurrentStaticRequests: 8,
            diagnostics: diagnostics);

        HeadlessBrowserProcessHost? browserHost = null;
        try
        {
            browserHost = HeadlessBrowserProcessHost.TryLaunch(browserPath, cdpPort);
            if (browserHost is null)
                return new Error("Verify.BrowserLaunchFailed", $"Failed to start browser process '{browserPath}'.", ErrorType.Failure);

            var wsUrl = await browserHost.WaitForCdpWebSocketUrlAsync(cdpPort, ct);
            if (string.IsNullOrWhiteSpace(wsUrl))
            {
                var stderrSnippet = await browserHost.TryReadStderrSnippetAsync();
                return new Error(
                    "Verify.CdpConnectFailed",
                    $"Timed out waiting for headless browser CDP endpoint on port {cdpPort}. {stderrSnippet}".Trim(),
                    ErrorType.Failure,
                    Hint: "If running in a restricted sandbox, retry with --static-only or allow browser launch.");
            }

            var cdpOutcome = await _cdpSession.InspectAsync(
                wsUrl,
                $"http://127.0.0.1:{staticPort}/{Uri.EscapeDataString(entryFileName)}",
                fullDir,
                captureOverlayScreenshots: !isSingleFile,
                ct);

            await StopServerQuietlyAsync(serverCts, listener, serverTask);

            slidesChecked = Math.Max(slidesChecked, cdpOutcome.SlidesChecked);
            imagesChecked = Math.Max(imagesChecked, cdpOutcome.ImagesChecked);
            consoleErrors.AddRange(cdpOutcome.ConsoleErrors);
            brokenAssets.AddRange(cdpOutcome.BrokenAssets);
            while (httpFailures.TryDequeue(out var httpErr))
                brokenAssets.Add(httpErr);
            overflowIssues.AddRange(cdpOutcome.OverflowIssues);
            katexErrors.AddRange(cdpOutcome.KatexErrors);

            var distinctConsole = consoleErrors.Distinct(StringComparer.Ordinal).ToList();
            var distinctBroken = brokenAssets.Distinct(StringComparer.Ordinal).ToList();
            var distinctOverflow = overflowIssues.Distinct(StringComparer.Ordinal).ToList();
            var distinctKatex = katexErrors.Distinct(StringComparer.Ordinal).ToList();
            var overlayShots = cdpOutcome.OverlayScreenshots.Count > 0 ? cdpOutcome.OverlayScreenshots : null;

            bool passed = distinctConsole.Count == 0 && distinctBroken.Count == 0 && distinctOverflow.Count == 0 && distinctKatex.Count == 0;
            var engineName = $"cdp:{Path.GetFileNameWithoutExtension(browserPath)}";
            var targetLabel = isSingleFile ? indexPath : fullDir;
            var preliminary = new WebAppVerificationReport(
                passed, targetLabel, engineName, slidesChecked, imagesChecked,
                distinctConsole, distinctBroken, distinctOverflow, distinctKatex, null, overlayShots);
            var reportPath = isSingleFile ? null : await TryWriteReportFileAsync(fullDir, preliminary, cancellationToken);
            return preliminary with { ReportPath = reportPath };
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return new Error("Verify.Timeout", $"Headless browser verification timed out after {timeoutSeconds}s.", ErrorType.Failure);
        }
        finally
        {
            await StopServerQuietlyAsync(serverCts, listener, serverTask);
            if (browserHost is not null)
                await browserHost.DisposeAsync();
        }
    }

    private static async Task<bool> HandleStaticRequestAsync(
        HttpListenerContext ctx,
        string fullRoot,
        ConcurrentQueue<string> httpFailures,
        CancellationToken ct)
    {
        var relPath = (ctx.Request.Url?.AbsolutePath ?? "/").TrimStart('/');
        if (string.IsNullOrWhiteSpace(relPath)) relPath = "index.html";
        if (string.Equals(relPath, "favicon.ico", StringComparison.OrdinalIgnoreCase))
        {
            await LocalHttpServerLoop.TryWriteNoContentAsync(ctx.Response);
            return false;
        }

        relPath = string.Join('/', relPath.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString));
        if (!await WebHostUtilities.TryServeStaticFileAsync(ctx.Response, fullRoot, relPath, addSvgSandboxHeader: false, ct))
        {
            if (!CdpInspectionSession.IsOptionalProbeUrl("/" + relPath))
                httpFailures.Enqueue($"HTTP 404: /{relPath}");
            await LocalHttpServerLoop.TryWriteStatusAsync(ctx.Response, 404, ct);
        }
        return false;
    }

    private static async Task StopServerQuietlyAsync(
        CancellationTokenSource serverCts,
        HttpListener listener,
        Task serverTask)
    {
        try { serverCts.Cancel(); } catch { }
        try { listener.Stop(); } catch { }
        try { await serverTask.WaitAsync(TimeSpan.FromMilliseconds(400), CancellationToken.None); } catch { }
    }

    private static async Task<string?> TryWriteReportFileAsync(string webDir, WebAppVerificationReport report, CancellationToken ct)
    {
        try
        {
            var reportsDir = Path.Combine(webDir, "reports");
            Directory.CreateDirectory(reportsDir);
            var reportPath = Path.Combine(reportsDir, "verify.latest.json");
            var withPath = report with { ReportPath = reportPath };
            await File.WriteAllTextAsync(reportPath, JsonSerializer.Serialize(withPath, ReportJsonOptions), ct);
            return reportPath;
        }
        catch
        {
            return null;
        }
    }
}
