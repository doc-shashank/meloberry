using Meloberry.Domain.Kernel;
using Meloberry.Infrastructure.Verification;
using Meloberry.TestSupport;
using Xunit;

namespace Meloberry.UnitTests.Verification;

public sealed class WebAppVerificationTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new();

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task StaticBundleValidator_ValidMultiFileBundle_ReportsSlidesAndImagesWithZeroErrors()
    {
        var dir = _fx.SubDir("valid_bundle");
        Directory.CreateDirectory(Path.Combine(dir, "assets"));
        await TestAssets.WritePngAsync(Path.Combine(dir, "assets", "fig.png"));
        await File.WriteAllTextAsync(Path.Combine(dir, "styles.css"), "body { color: #111; }");
        await File.WriteAllTextAsync(
            Path.Combine(dir, "app.js"),
            """const DATA = {"slides":[{"id":"s1","imagePath":"assets/fig.png","html":"<img src=\"assets/fig.png\">"}]};""");
        var indexPath = Path.Combine(dir, "index.html");
        await File.WriteAllTextAsync(
            indexPath,
            """<!doctype html><html><head><link rel="stylesheet" href="styles.css"></head><body><script src="app.js"></script></body></html>""");

        var validator = new StaticBundleValidator();
        var broken = new List<string>();
        var consoleErrors = new List<string>();

        var result = await validator.ValidateAsync(dir, indexPath, isSingleFile: false, broken, consoleErrors, CancellationToken.None);

        Assert.Equal(1, result.SlideCount);
        Assert.Equal(2, result.ImageCount);
        Assert.Empty(broken);
        Assert.Empty(consoleErrors);
    }

    [Fact]
    public async Task StaticBundleValidator_MissingStylesAndAppJs_ReportsBrokenAssets()
    {
        var dir = _fx.SubDir("missing_core_assets");
        var indexPath = Path.Combine(dir, "index.html");
        await File.WriteAllTextAsync(indexPath, "<!doctype html><html><body></body></html>");

        var validator = new StaticBundleValidator();
        var broken = new List<string>();
        var consoleErrors = new List<string>();

        var result = await validator.ValidateAsync(dir, indexPath, isSingleFile: false, broken, consoleErrors, CancellationToken.None);

        Assert.Equal(0, result.SlideCount);
        Assert.Contains(broken, m => m.Contains("styles.css", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(broken, m => m.Contains("app.js", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task StaticBundleValidator_MissingDataDeclarationOrSlidesArray_ReportsConsoleError()
    {
        var dir = _fx.SubDir("invalid_data");
        await File.WriteAllTextAsync(Path.Combine(dir, "styles.css"), "body{}");
        await File.WriteAllTextAsync(Path.Combine(dir, "app.js"), "const DATA = {\"title\":\"NoSlides\"};");
        var indexPath = Path.Combine(dir, "index.html");
        await File.WriteAllTextAsync(
            indexPath,
            """<!doctype html><html><head><link rel="stylesheet" href="styles.css"></head><body><script src="app.js"></script></body></html>""");

        var validator = new StaticBundleValidator();
        var broken = new List<string>();
        var consoleErrors = new List<string>();

        var result = await validator.ValidateAsync(dir, indexPath, isSingleFile: false, broken, consoleErrors, CancellationToken.None);

        Assert.Equal(0, result.SlideCount);
        Assert.Empty(broken);
        Assert.Contains(consoleErrors, m => m.Contains("slides", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task StaticBundleValidator_SingleFileHtml_ValidatesInlineStyleAndBrokenAssetRefs()
    {
        var dir = _fx.SubDir("single_file");
        var htmlPath = Path.Combine(dir, "lesson.html");
        await File.WriteAllTextAsync(
            htmlPath,
            """<!doctype html><html><body><script>const DATA = {"slides":[{"id":"s1","imagePath":"assets/missing.png"}]};</script></body></html>""");

        var validator = new StaticBundleValidator();
        var broken = new List<string>();
        var consoleErrors = new List<string>();

        var result = await validator.ValidateAsync(dir, htmlPath, isSingleFile: true, broken, consoleErrors, CancellationToken.None);

        Assert.Equal(1, result.SlideCount);
        Assert.Equal(1, result.ImageCount);
        Assert.Contains(broken, m => m.Contains("<style>", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(broken, m => m.Contains("assets/missing.png", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(consoleErrors);
    }

    [Fact]
    public async Task StaticBundleValidator_RejectsTraversalAssetPathsInHtmlAndData()
    {
        var dir = _fx.SubDir("traversal_bundle");
        await File.WriteAllTextAsync(Path.Combine(dir, "styles.css"), "body{}");
        await File.WriteAllTextAsync(
            Path.Combine(dir, "app.js"),
            """const DATA = {"slides":[{"id":"s1","imagePath":"../secret.png"}]};""");
        var indexPath = Path.Combine(dir, "index.html");
        await File.WriteAllTextAsync(
            indexPath,
            """<!doctype html><html><head><link rel="stylesheet" href="styles.css"><link rel="icon" href="../escape.ico"></head><body><script src="app.js"></script></body></html>""");

        var validator = new StaticBundleValidator();
        var broken = new List<string>();
        var consoleErrors = new List<string>();

        await validator.ValidateAsync(dir, indexPath, isSingleFile: false, broken, consoleErrors, CancellationToken.None);

        Assert.Contains(broken, m => m.Contains("../escape.ico", StringComparison.Ordinal));
        Assert.Contains(broken, m => m.Contains("../secret.png", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("http://127.0.0.1:8080/favicon.ico", true)]
    [InlineData("http://127.0.0.1:8080/preview-index.js?v=2", true)]
    [InlineData("http://127.0.0.1:8080/preview-index.json#top", true)]
    [InlineData("http://127.0.0.1:8080/assets/fig.png", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void CdpInspectionSession_IsOptionalProbeUrl_ClassifiesExpectedUrls(string? url, bool expected)
    {
        Assert.Equal(expected, CdpInspectionSession.IsOptionalProbeUrl(url));
    }

    [Fact]
    public async Task CdpHeadlessWebAppVerifier_MissingTargetDirectory_ReturnsTargetNotFound()
    {
        var verifier = new CdpHeadlessWebAppVerifier();
        var missingDir = Path.Combine(_fx.TempRoot, "does_not_exist");

        var res = await verifier.VerifyAsync(missingDir, staticOnly: true);

        Assert.False(res.IsSuccess);
        Assert.Equal("Verify.TargetNotFound", res.Error!.Code);
        Assert.Equal(ErrorType.NotFound, res.Error.Type);
    }

    [Fact]
    public async Task CdpHeadlessWebAppVerifier_StaticOnly_WritesReportAndReturnsPassed()
    {
        var dir = _fx.SubDir("verifier_static_ok");
        await File.WriteAllTextAsync(Path.Combine(dir, "styles.css"), "body{}");
        await File.WriteAllTextAsync(Path.Combine(dir, "app.js"), """const DATA = {"slides":[{"id":"s1"}]};""");
        await File.WriteAllTextAsync(
            Path.Combine(dir, "index.html"),
            """<!doctype html><html><head><link rel="stylesheet" href="styles.css"></head><body><script src="app.js"></script></body></html>""");

        var verifier = new CdpHeadlessWebAppVerifier();
        var res = await verifier.VerifyAsync(dir, staticOnly: true);

        Assert.True(res.IsSuccess);
        Assert.True(res.Value.Passed);
        Assert.Equal("static-verifier", res.Value.Engine);
        Assert.Equal(1, res.Value.SlidesChecked);
        Assert.False(string.IsNullOrWhiteSpace(res.Value.ReportPath));
        Assert.True(File.Exists(res.Value.ReportPath));
    }

    [Fact]
    public async Task CdpHeadlessWebAppVerifier_InvalidExplicitBrowserPath_ReturnsBrowserNotFound()
    {
        var dir = _fx.SubDir("verifier_bad_browser");
        await File.WriteAllTextAsync(Path.Combine(dir, "styles.css"), "body{}");
        await File.WriteAllTextAsync(Path.Combine(dir, "app.js"), """const DATA = {"slides":[]};""");
        await File.WriteAllTextAsync(
            Path.Combine(dir, "index.html"),
            """<!doctype html><html><head><link rel="stylesheet" href="styles.css"></head><body><script src="app.js"></script></body></html>""");

        var prev = Environment.GetEnvironmentVariable("MBY_BROWSER_PATH");
        try
        {
            Environment.SetEnvironmentVariable("MBY_BROWSER_PATH", Path.Combine(_fx.TempRoot, "missing_browser.exe"));
            var resolved = BrowserExecutableLocator.ResolveBrowserExecutable(out var envErr);
            Assert.Null(resolved);
            Assert.Contains("missing_browser.exe", envErr);

            var verifier = new CdpHeadlessWebAppVerifier();
            var res = await verifier.VerifyAsync(dir, staticOnly: false);

            Assert.False(res.IsSuccess);
            Assert.Equal("Verify.BrowserNotFound", res.Error!.Code);
        }
        finally
        {
            Environment.SetEnvironmentVariable("MBY_BROWSER_PATH", prev);
        }
    }

    [Fact]
    public void CdpVerifyScript_TargetsCurrentQuestionStripAndCaseStudyDom()
    {
        var asm = typeof(CdpHeadlessWebAppVerifier).Assembly;
        using var stream = asm.GetManifestResourceStream("Meloberry.Infrastructure.Verification.Assets.cdp-verify.js");
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream!);
        var script = reader.ReadToEnd();

        Assert.Contains(".mby-q-box", script, StringComparison.Ordinal);
        Assert.DoesNotContain(".mby-strip-box", script, StringComparison.Ordinal);
        Assert.DoesNotContain(".mby-case-tab", script, StringComparison.Ordinal);
    }
}
