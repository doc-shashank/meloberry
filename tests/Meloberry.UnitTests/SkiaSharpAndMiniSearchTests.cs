using Meloberry.Application.Media;
using Meloberry.Application.Orchestration;
using Meloberry.Domain.Pdf.Documents;
using Meloberry.Infrastructure.Kernel;
using Meloberry.Infrastructure.Media;
using Meloberry.Infrastructure.Pdf.Extraction;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.UnitTests;

public sealed class SkiaSharpAndMiniSearchTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_skia_minisearch");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public void RgbImageEncoder_EncodesPngJpegAndWebp_WithValidMagicBytesAndDimensions()
    {
        const int w = 64, h = 48;
        var rgb = BuildGradientRgb(w, h);

        // PNG with DPI pHYs chunk
        var pngBytes = RgbImageEncoder.EncodeRgb(rgb, w, h, "png", dpi: 220, quality: 90);
        Assert.True(pngBytes.Length > 32);
        Assert.Equal([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], pngBytes[..8]);
        var pngPath = Path.Combine(_fx.SubDir("enc"), "out.png");
        File.WriteAllBytes(pngPath, pngBytes);
        Assert.True(MediaFileProbe.TryProbeRasterDimensions(pngPath, out int pw, out int ph));
        Assert.Equal(w, pw);
        Assert.Equal(h, ph);
        Assert.True(ContainsChunk(pngBytes, "pHYs"u8), "PNG output must preserve pHYs DPI metadata chunk.");

        // JPEG
        var jpgBytes = RgbImageEncoder.EncodeRgb(rgb, w, h, "jpg", dpi: 150, quality: 85);
        Assert.True(jpgBytes.Length > 32);
        Assert.Equal(0xFF, jpgBytes[0]);
        Assert.Equal(0xD8, jpgBytes[1]);
        var jpgPath = Path.Combine(_fx.SubDir("enc"), "out.jpg");
        File.WriteAllBytes(jpgPath, jpgBytes);
        Assert.True(MediaFileProbe.TryProbeRasterDimensions(jpgPath, out int jw, out int jh));
        Assert.Equal(w, jw);
        Assert.Equal(h, jh);

        // WebP (RIFF....WEBP)
        var webpBytes = RgbImageEncoder.EncodeRgb(rgb, w, h, "webp", dpi: 150, quality: 85);
        Assert.True(webpBytes.Length > 20);
        Assert.Equal("RIFF"u8.ToArray(), webpBytes[..4]);
        Assert.Equal("WEBP"u8.ToArray(), webpBytes[8..12]);
        var webpPath = Path.Combine(_fx.SubDir("enc"), "out.webp");
        File.WriteAllBytes(webpPath, webpBytes);
        Assert.True(MediaFileProbe.TryProbeRasterDimensions(webpPath, out int ww, out int wh));
        Assert.Equal(w, ww);
        Assert.Equal(h, wh);
    }

    [Fact]
    public async Task NativeImageProcessor_GeneratesCachedThumbnailAndOptimizes_WebpSourceImages()
    {
        var opts = new MeloberryStorageOptions { AppDataDirectory = _fx.SubDir("appdata_webp") };
        var processor = new NativeImageProcessor(opts);
        Assert.True(processor.IsSupported);

        var webpPath = Path.Combine(_fx.SubDir("webp_src"), "diagram.webp");
        var rgb = BuildGradientRgb(320, 200);
        var webpBytes = RgbImageEncoder.EncodeRgb(rgb, 320, 200, "webp", dpi: 150, quality: 85);
        Assert.Equal("WEBP"u8.ToArray(), webpBytes[8..12]);
        await File.WriteAllBytesAsync(webpPath, webpBytes);

        var probe = await processor.ProbeDimensionsAsync(webpPath);
        Assert.True(probe.IsSuccess, probe.Error?.Description);
        Assert.Equal(320, probe.Value.Width);
        Assert.Equal(200, probe.Value.Height);

        var thumb = await processor.GetOrCreateThumbnailAsync(webpPath, cacheKey: "webp_thumb_test", maxDimensionPx: 120);
        Assert.True(thumb.IsSuccess, thumb.Error?.Description);
        Assert.Equal(120, thumb.Value.Width);
        Assert.Equal(75, thumb.Value.Height);
        Assert.NotEqual(Path.GetFullPath(webpPath), Path.GetFullPath(thumb.Value.ThumbnailFilePath));
        Assert.True(File.Exists(thumb.Value.ThumbnailFilePath));

        var optDir = _fx.SubDir("webp_opt");
        var opt = await processor.OptimizeImageAsync(
            webpPath,
            optDir,
            new ImageOptimizationOptions(MaxDimensionPx: 256, JpegQuality: 85, ConvertLargePngPhotosToJpeg: false));
        Assert.True(opt.IsSuccess, opt.Error?.Description);
        Assert.True(opt.Value.WasModified);
        Assert.Equal(256, opt.Value.OptimizedWidth);
        Assert.Equal(160, opt.Value.OptimizedHeight);
        Assert.True(File.Exists(opt.Value.OutputFilePath));
    }

    [Fact]
    public void OverlayDrawer_DrawPageOverlay_DrawsFigureCaptionAndMaskAnnotations()
    {
        const int w = 240, h = 240;
        var rgb = new byte[w * h * 3];
        Array.Fill(rgb, (byte)255);
        var original = (byte[])rgb.Clone();

        var page = PdfPageInfo.Create(1, 240, 240).Value;
        var fig = DocumentFigure.Create(
            "fig_1",
            "doc_1",
            1,
            FigureCategory.Diagram,
            new BoundingBox(40, 40, 140, 120),
            page,
            0.95,
            caption: null,
            label: "Figure 1",
            source: DetectionSource.Manual,
            captionBoundingBox: new BoundingBox(40, 165, 140, 25)).Value;
        Assert.True(fig.AddLabelMask(new BoundingBox(60, 60, 40, 20), page, style: ObfuscationStyle.Solid).IsSuccess);
        Assert.True(fig.AddLabelMask(
            PolygonRegion.Create([new PdfPoint(135, 90), new PdfPoint(160, 130), new PdfPoint(110, 130)]).Value,
            page,
            style: ObfuscationStyle.Blur).IsSuccess);

        OverlayDrawer.DrawPageOverlay(rgb, w, h, page, [fig]);

        // Corners untouched
        Assert.Equal(original[0], rgb[0]);
        Assert.Equal(original[1], rgb[1]);
        Assert.Equal(original[2], rgb[2]);

        // Figure outline / badge area must be modified
        bool anyChanged = false;
        for (int i = 0; i < rgb.Length; i++)
        {
            if (rgb[i] != original[i]) { anyChanged = true; break; }
        }
        Assert.True(anyChanged, "OverlayDrawer should paint figure, caption, and mask annotations.");
    }

    [Fact]
    public async Task WebAppGenerator_BundlesMinisearchInMultiFileAndSingleFileOutputs()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var apply = scope.ServiceProvider.GetRequiredService<ApplySpecHandler>();
        var build = scope.ServiceProvider.GetRequiredService<BuildWebAppHandler>();

        var appliedRes = await apply.HandleAsync(new ApplySpecCommand(
            null,
            """{"schemaVersion":"0.0","title":"Pharmacology","components":[{"id":"art_1","kind":"article","title":"Cholinergic Drugs","specs":[{"id":"b1","topic":"callout","data":{"tone":"pearl","title":"Synaptic Transmission","text":"Acetylcholinesterase inhibitors increase acetylcholine at the synaptic cleft."}}]}]}""",
            _fx.WorkDir));
        Assert.True(appliedRes.IsSuccess, appliedRes.Error?.Description);
        var applied = appliedRes.Value;

        // 1. Multi-file WebApp output
        var multiOut = Path.Combine(_fx.TempRoot, "web_minisearch_multi");
        var multiRes = await build.HandleAsync(new BuildWebAppCommand(applied.TargetId, multiOut, StaticVerifyOnly: true));
        Assert.True(multiRes.IsSuccess, multiRes.Error?.Description);
        var miniJsPath = Path.Combine(multiOut, "minisearch", "minisearch.min.js");
        Assert.True(File.Exists(miniJsPath), "Multi-file WebApp must emit minisearch/minisearch.min.js.");
        var multiHtml = await File.ReadAllTextAsync(Path.Combine(multiOut, "index.html"));
        Assert.Contains("src=\"minisearch/minisearch.min.js\"", multiHtml, StringComparison.Ordinal);
        var appJs = await File.ReadAllTextAsync(Path.Combine(multiOut, "app.js"));
        Assert.Contains("MiniSearch", appJs, StringComparison.Ordinal);

        // 2. Single-file HTML output
        var singleOut = Path.Combine(_fx.TempRoot, "web_minisearch_single.html");
        var singleRes = await build.HandleAsync(new BuildWebAppCommand(applied.TargetId, singleOut, SingleFile: true, StaticVerifyOnly: true));
        Assert.True(singleRes.IsSuccess, singleRes.Error?.Description);
        var singleHtml = await File.ReadAllTextAsync(singleOut);
        Assert.Contains("MiniSearch", singleHtml, StringComparison.Ordinal);
        Assert.Contains("new MiniSearch", singleHtml, StringComparison.Ordinal);
    }

    [Fact]
    public void OpenSourceNotice_ExistsAtRepoRoot_InInstaller_AndInGuiSettings()
    {
        var repoRoot = FindRepoRoot();
        var noticePath = Path.Combine(repoRoot, "NOTICE.txt");
        Assert.True(File.Exists(noticePath), "Repository root must contain NOTICE.txt.");

        var noticeText = File.ReadAllText(noticePath);
        Assert.Contains("SkiaSharp", noticeText, StringComparison.Ordinal);
        Assert.Contains("MiniSearch", noticeText, StringComparison.Ordinal);
        Assert.Contains("KaTeX", noticeText, StringComparison.Ordinal);
        Assert.Contains("Markdig", noticeText, StringComparison.Ordinal);
        Assert.Contains("PDFiumCore", noticeText, StringComparison.Ordinal);
        Assert.Contains("Microsoft.ML.OnnxRuntime.Managed", noticeText, StringComparison.Ordinal);
        Assert.Contains("Microsoft.Web.WebView2", noticeText, StringComparison.Ordinal);
        Assert.Contains("MIT License", noticeText, StringComparison.OrdinalIgnoreCase);

        var issText = File.ReadAllText(Path.Combine(repoRoot, "installer", "meloberry.iss"));
        Assert.Contains("NOTICE.txt", issText, StringComparison.Ordinal);

        var settingsJs = File.ReadAllText(Path.Combine(repoRoot, "src", "apps", "Meloberry.Gui", "WebAssets", "js", "domains", "shell", "settings-modal.js"));
        Assert.Contains("Open Source Notice", settingsJs, StringComparison.Ordinal);
        Assert.Contains("shell.notices.get", settingsJs, StringComparison.Ordinal);
    }

    private static byte[] BuildGradientRgb(int w, int h)
    {
        var rgb = new byte[w * h * 3];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 3;
                rgb[i] = (byte)((x * 255) / Math.Max(1, w - 1));
                rgb[i + 1] = (byte)((y * 255) / Math.Max(1, h - 1));
                rgb[i + 2] = (byte)((x + y) % 256);
            }
        }
        return rgb;
    }

    private static bool ContainsChunk(byte[] png, ReadOnlySpan<byte> chunkType)
    {
        for (int i = 8; i <= png.Length - 4; i++)
        {
            if (png.AsSpan(i, 4).SequenceEqual(chunkType))
                return true;
        }
        return false;
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Meloberry.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not locate Meloberry.sln from test output directory.");
    }
}
