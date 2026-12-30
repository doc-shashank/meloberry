using Meloberry.Application.AgentBridge;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Media;
using Meloberry.Application.Pdf.Configuration;
using Meloberry.Application.Pdf.Documents;
using Meloberry.Cli.Abstractions;
using Meloberry.Cli.Hosting;
using Meloberry.Domain.Analytics;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Pdf.Documents;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.DependencyInjection;
using System.IO.Compression;
using System.Text.Json;
using System.Text;
using Xunit;

namespace Meloberry.CliTests;

public sealed class PdfCliContractTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_cli_pdf_native");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task MbyPdf_RuntimeStatus_AndGuiOnlySubcommandsRejected()
    {
        // 1. mby pdf runtime status --json
        var cStatus = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["pdf", "runtime", "status", "--json"], cStatus, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(cStatus.StandardOutput))
        {
            Assert.True(doc.RootElement.GetProperty("success").GetBoolean());
            var data = doc.RootElement.GetProperty("data");
            Assert.True(data.GetProperty("pdfEngineAvailable").GetBoolean());
            Assert.False(string.IsNullOrWhiteSpace(data.GetProperty("activeInferenceEngine").GetString()));
        }

        // 2. Removed/GUI-only PDF subcommands are rejected from CLI surface (handlers stay registered for PdfRpcController)
        foreach (var removed in new[]
        {
            new[] { "pdf", "index", "sample.pdf", "--json" },
            new[] { "pdf", "ls", "--json" },
            new[] { "pdf", "get", "Doc_000", "--json" },
            new[] { "pdf", "ocr", "Fig_000", "--json" },
            new[] { "pdf", "latex", "Fig_000", "--json" },
            new[] { "pdf", "masks", "list", "Fig_000", "--json" },
            new[] { "pdf", "masks", "add", "Fig_000", "--box", "10,10,50,50", "--json" },
            new[] { "pdf", "cache", "clear", "--json" },
            new[] { "pdf", "runtime", "uninstall", "--keep-model", "--json" },
            new[] { "pdf", "config", "get", "--json" },
            new[] { "pdf", "model", "info", "--json" },
            new[] { "pdf", "cache", "status", "--json" },
            new[] { "pdf", "add", "Doc_000", "--page", "1", "--box", "10,10,50,50", "--json" },
            new[] { "pdf", "patch", "Fig_000", "--caption", "X", "--json" },
            new[] { "pdf", "rm", "Doc_000", "--json" },
            new[] { "pdf", "apply-spec", "Fig_000", "--topic", "image", "--json" },
            new[] { "pdf", "batch-apply", "-", "--json" },
            new[] { "pdf", "unpack-draft", "Doc_000", "--json" },
            new[] { "pdf", "resolve-citation", "--page", "1", "--json" }
        })
        {
            var c = new TestConsole();
            Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(removed, c, _fx.AppDataDir));
        }
    }

    [Fact]
    public async Task MbyPdf_RenderExtractOutlineTextAndUnpack_FullWorkflow()
    {
        var prevOffline = Environment.GetEnvironmentVariable("MBY_OFFLINE");
        Environment.SetEnvironmentVariable("MBY_OFFLINE", "1");
        try
        {
        var ws = _fx.SubDir("pdf_ws");
        var pdfPath = Path.Combine(ws, "sample_chapter.pdf");
        await File.WriteAllBytesAsync(pdfPath, BuildSamplePdfBytes());

        // 1. Index PDF via Application handler (Studio owns pdf index/ls/get/masks)
        string docId;
        string figId;
        using (var sp = CliApplicationRunner.BuildServiceProvider(_fx.AppDataDir))
        using (var scope = sp.CreateScope())
        {
            var ingest = scope.ServiceProvider.GetRequiredService<Meloberry.Application.Media.IngestPdfWithCacheHandler>();
            var idxRes = await ingest.HandleAsync(new Meloberry.Application.Media.IngestPdfWithCacheCommand(pdfPath, ws, Offline: true));
            Assert.True(idxRes.IsSuccess, idxRes.Error?.Description);
            docId = idxRes.Value.Summary.DocumentId;
            Assert.StartsWith("Doc_", docId, StringComparison.Ordinal);

            var addFig = scope.ServiceProvider.GetRequiredService<AddManualFigureHandler>();
            var addRes = await addFig.HandleAsync(new AddManualFigureCommand(
                docId, 1, 75, 495, 235, 175, Category: "diagram", Caption: "Updated Diagram", FigureNumber: "2.9"));
            Assert.True(addRes.IsSuccess, addRes.Error?.Description);
            figId = addRes.Value.FigureId;
            Assert.StartsWith("Fig_", figId, StringComparison.Ordinal);

            // Seed 2 masks via Application handler (Studio owns pdf masks; CLI extract --emit-boxes-json consumes them)
            var addMask = scope.ServiceProvider.GetRequiredService<AddFigureMaskHandler>();
            var rectMaskRes = await addMask.HandleAsync(new AddFigureMaskCommand(
                figId, 105, 570, 95, 20, LabelText: "Encoder Block", Style: "solid", ColorHex: "#1E293B"));
            Assert.True(rectMaskRes.IsSuccess, rectMaskRes.Error?.Description);
            Assert.Equal(1, rectMaskRes.Value.TotalMasks);

            var polyMaskRes = await addMask.HandleAsync(new AddFigureMaskCommand(
                figId, 0, 0, 0, 0, LabelText: "Polygon Region", Style: "blur",
                Polygon: [new PdfPoint(100, 520), new PdfPoint(180, 520), new PdfPoint(180, 550), new PdfPoint(100, 550)]));
            Assert.True(polyMaskRes.IsSuccess, polyMaskRes.Error?.Description);
            Assert.Equal(2, polyMaskRes.Value.TotalMasks);
        }

        // 2. mby pdf render <docId> & relative path with --workspace
        var renderOut = _fx.SubDir("rendered_pages");
        var cRender = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["pdf", "render", docId, "--pages", "1", "--dpi", "96", "--overlay", "-o", renderOut, "--json"], cRender, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(cRender.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            Assert.Equal(1, data.GetProperty("renderedCount").GetInt32());
            var renderedImg = data.GetProperty("artifacts")[0].GetProperty("outputImagePath").GetString()!;
            Assert.True(File.Exists(renderedImg));
        }

        var renderRelOut = _fx.SubDir("rendered_pages_rel");
        var cRenderRel = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["pdf", "render", "sample_chapter.pdf", "--workspace", ws, "--pages", "1", "--dpi", "96", "-o", renderRelOut, "--json"], cRenderRel, _fx.AppDataDir));
        Assert.Equal(1, JsonDocument.Parse(cRenderRel.StandardOutput).RootElement.GetProperty("data").GetProperty("renderedCount").GetInt32());

        // 3. mby pdf extract <docId> <figId> --workspace <ws> --padding 4 --emit-boxes-json --for relabel (unmasked + boxes)
        var cExtractBad = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["pdf", "extract", docId, figId, "--workspace", ws, "--obfuscate-labels", "--emit-boxes-json", "--for", "relabel", "--json"],
            cExtractBad, _fx.AppDataDir));

        var cExtract = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["pdf", "extract", docId, figId, "--workspace", ws, "--padding", "4", "--emit-boxes-json", "--for", "relabel", "--json"],
            cExtract, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(cExtract.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            Assert.Equal(1, data.GetProperty("extractedCount").GetInt32());
            var art = data.GetProperty("artifacts")[0];
            var relImg = art.GetProperty("imagePath").GetString()!;
            Assert.True(File.Exists(Path.Combine(ws, relImg.Replace('/', Path.DirectorySeparatorChar))));
            Assert.True(art.GetProperty("boxes").GetArrayLength() >= 2);
        }

        // 4. mby pdf outline, text, and unpack
        var cOutline = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["pdf", "outline", docId, "--source", "headings", "--json"], cOutline, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(cOutline.StandardOutput))
        {
            Assert.Equal(docId, doc.RootElement.GetProperty("data").GetProperty("documentId").GetString());
            Assert.True(doc.RootElement.GetProperty("data").GetProperty("nodes").GetArrayLength() >= 1);
        }

        var cText = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["pdf", "text", pdfPath, "--workspace", ws, "--json"], cText, _fx.AppDataDir));
        Assert.True(JsonDocument.Parse(cText.StandardOutput).RootElement.GetProperty("success").GetBoolean());

        var cUnpack = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["pdf", "unpack", pdfPath, "--workspace", ws, "--pattern", "single", "--json"], cUnpack, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(cUnpack.StandardOutput))
        {
            Assert.True(doc.RootElement.GetProperty("success").GetBoolean(), cUnpack.StandardOutput);
            Assert.True(doc.RootElement.GetProperty("data").GetProperty("sectionCount").GetInt32() >= 1);
        }
        }
        finally
        {
            Environment.SetEnvironmentVariable("MBY_OFFLINE", prevOffline);
        }
    }

    [Fact]
    public async Task MbyPdf_OutlineAndPlainRender_AvoidAutoInstall_And_RespectSavedAutoInstallDefault()
    {
        var prevOffline = Environment.GetEnvironmentVariable("MBY_OFFLINE");
        Environment.SetEnvironmentVariable("MBY_OFFLINE", null);
        try
        {
            var ws = _fx.SubDir("pdf_no_autodownload_ws");
            var pdfPath = Path.Combine(ws, "sample_outline.pdf");
            await File.WriteAllBytesAsync(pdfPath, BuildSamplePdfBytes());

            // 1. Fresh AppData without --offline or MBY_OFFLINE: pdf outline must NOT trigger ONNX download and must emit runtime warnings
            var appDataOutline = _fx.SubDir("appdata_outline");
            var cOutline = new TestConsole();
            Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
                ["pdf", "outline", pdfPath, "--json"], cOutline, appDataOutline));
            Assert.False(Directory.Exists(Path.Combine(appDataOutline, "onnx")), "pdf outline should not trigger automatic ONNX runtime download.");
            using (var doc = JsonDocument.Parse(cOutline.StandardOutput))
            {
                var data = doc.RootElement.GetProperty("data");
                Assert.True(data.GetProperty("nodes").GetArrayLength() >= 1);
                Assert.True(data.TryGetProperty("warnings", out var warnings) && warnings.GetArrayLength() >= 1);
                Assert.Contains("mby pdf runtime install", warnings[0].GetString() ?? string.Empty);
            }

            // 2. Plain pdf render (without --overlay) must NOT trigger ONNX download
            var appDataRender = _fx.SubDir("appdata_render");
            var renderOut = _fx.SubDir("render_out");
            var cRender = new TestConsole();
            Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
                ["pdf", "render", pdfPath, "--pages", "1", "-o", renderOut, "--json"], cRender, appDataRender));
            Assert.False(Directory.Exists(Path.Combine(appDataRender, "onnx")), "plain pdf render should not trigger automatic ONNX runtime download.");

            // 3. pdf render --overlay must honor persisted PdfExtractionDefaultsProfile (AutoInstallRuntime = false)
            var appDataOverlay = _fx.SubDir("appdata_overlay_defaults");
            using (var sp = CliApplicationRunner.BuildServiceProvider(appDataOverlay))
            using (var scope = sp.CreateScope())
            {
                var updateDefaults = scope.ServiceProvider.GetRequiredService<UpdatePdfDefaultsHandler>();
                var upd = await updateDefaults.HandleAsync(new UpdatePdfDefaultsCommand(AutoInstallRuntime: false));
                Assert.True(upd.IsSuccess, upd.Error?.Description);
            }

            var overlayOut = _fx.SubDir("overlay_out");
            var cOverlay = new TestConsole();
            Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
                ["pdf", "render", pdfPath, "--pages", "1", "--overlay", "-o", overlayOut, "--json"], cOverlay, appDataOverlay));
            Assert.False(Directory.Exists(Path.Combine(appDataOverlay, "onnx")), "pdf render --overlay should honor AutoInstallRuntime=false from defaults.");
        }
        finally
        {
            Environment.SetEnvironmentVariable("MBY_OFFLINE", prevOffline);
        }
    }

    private static byte[] BuildSamplePdfBytes()
    {
        var rgbPixels = new byte[16 * 16 * 3];
        for (int i = 0; i < rgbPixels.Length; i += 3)
        {
            rgbPixels[i] = 45;
            rgbPixels[i + 1] = 120;
            rgbPixels[i + 2] = 220;
        }

        byte[] compressedImg;
        using (var ms = new MemoryStream())
        {
            using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
                z.Write(rgbPixels, 0, rgbPixels.Length);
            compressedImg = ms.ToArray();
        }

        string p1Content =
            "BT /F1 18 Tf 72 720 Td (Chapter 1: System Architecture) Tj ET\n" +
            "BT /F1 11 Tf 72 695 Td (This chapter introduces the core pipeline components and throughput benchmarks.) Tj ET\n" +
            "q 220 0 0 160 80 500 cm /Im1 Do Q\n" +
            "BT /F1 12 Tf 110 580 Td (Encoder Block) Tj ET\n" +
            "BT /F1 11 Tf 82 478 Td (Fig. 2.1: Sample Architecture) Tj ET\n" +
            "1.5 w 0.1 0.2 0.3 RG 0.3 0.6 0.9 rg\n" +
            "90 160 50 90 re B 170 160 50 120 re B 80 160 m 260 160 l S\n" +
            "BT /F1 11 Tf 82 138 Td (Fig. 2.2: Throughput Chart) Tj ET\n";

        using var pdf = new MemoryStream();
        void WriteAscii(string s)
        {
            var b = Encoding.Latin1.GetBytes(s);
            pdf.Write(b, 0, b.Length);
        }

        WriteAscii("%PDF-1.4\n");
        var offsets = new List<long>();
        void BeginObj(int id)
        {
            offsets.Add(pdf.Position);
            WriteAscii($"{id} 0 obj\n");
        }

        BeginObj(1);
        WriteAscii("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        BeginObj(2);
        WriteAscii("<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 612 792] >>\nendobj\n");
        BeginObj(3);
        WriteAscii("<< /Type /Page /Parent 2 0 R /Resources << /Font << /F1 4 0 R >> /XObject << /Im1 6 0 R >> >> /Contents 5 0 R >>\nendobj\n");
        BeginObj(4);
        WriteAscii("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n");
        BeginObj(5);
        WriteAscii($"<< /Length {Encoding.Latin1.GetByteCount(p1Content)} >>\nstream\n{p1Content}endstream\nendobj\n");
        BeginObj(6);
        WriteAscii($"<< /Type /XObject /Subtype /Image /Width 16 /Height 16 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode /Length {compressedImg.Length} >>\nstream\n");
        pdf.Write(compressedImg, 0, compressedImg.Length);
        WriteAscii("\nendstream\nendobj\n");

        long xrefOffset = pdf.Position;
        WriteAscii($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var off in offsets) WriteAscii($"{off:D10} 00000 n \n");
        WriteAscii($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xrefOffset}\n%%EOF\n");
        return pdf.ToArray();
    }
}

[Collection("CwdTests")]
public sealed class CliPdfUnpackAndCompactJsonTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_cli_unpack_compact");

    public void Dispose() => _fx.Dispose();

    private ServiceProvider BuildProviderWithFakePdf(FakePdfExtractionPort fakePdf) =>
        _fx.CreateProvider("appdata_fake_pdf", services =>
        {
            services.AddCli();
            services.Replace(ServiceDescriptor.Singleton<IPdfFigureExtractionPort>(fakePdf));
        });

    [Fact]
    public async Task PdfUnpack_SectionsPagesSingleAndOptions_ArrangeTextAndFiguresWithCompactManifest()
    {
        var ws = _fx.SubDir("unpack_ws");
        var pdfPath = Path.Combine(ws, "Hemostasis Chapter.pdf");
        await File.WriteAllTextAsync(pdfPath, "%PDF-1.4 fake");

        var fakePdf = new FakePdfExtractionPort(pdfPath);
        using var sp = BuildProviderWithFakePdf(fakePdf);

        // 1. Default --pattern sections
        var secC = new TestConsole();
        var secExit = await CliApplicationRunner.ExecuteWithProviderAsync(
            ["pdf", "unpack", pdfPath, "--workspace", ws, "--json"], secC, sp);
        Assert.True(secExit == ExitCodes.Success, $"unpack sections failed: {secC.StandardOutput}\n{secC.StandardError}");

        using (var doc = JsonDocument.Parse(secC.StandardOutput))
        {
            Assert.True(doc.RootElement.GetProperty("success").GetBoolean());
            var data = doc.RootElement.GetProperty("data");
            Assert.Equal("sections", data.GetProperty("pattern").GetString());
            Assert.Equal(2, data.GetProperty("sectionCount").GetInt32());
            Assert.Equal(2, data.GetProperty("figureCount").GetInt32());

            var manifestRel = data.GetProperty("manifestPath").GetString()!;
            var indexRel = data.GetProperty("indexPath").GetString()!;
            Assert.True(File.Exists(Path.Combine(ws, manifestRel.Replace('/', Path.DirectorySeparatorChar))));
            Assert.True(File.Exists(Path.Combine(ws, indexRel.Replace('/', Path.DirectorySeparatorChar))));

            var sections = data.GetProperty("sections").EnumerateArray().ToList();
            Assert.Equal("Primary Hemostasis", sections[0].GetProperty("title").GetString());
            Assert.Equal(1, sections[0].GetProperty("pageStart").GetInt32());
            Assert.Equal(2, sections[0].GetProperty("pageEnd").GetInt32());
            Assert.Equal(1, sections[0].GetProperty("figures").GetArrayLength());

            var fig1 = sections[0].GetProperty("figures")[0];
            Assert.Equal("Platelet fibrin plug", fig1.GetProperty("caption").GetString());
            Assert.True(fig1.GetProperty("needsReview").GetBoolean());
            var fig1ImgRel = fig1.GetProperty("imagePath").GetString()!;
            Assert.True(File.Exists(Path.Combine(ws, fig1ImgRel.Replace('/', Path.DirectorySeparatorChar))));

            var sec0Path = Path.Combine(ws, sections[0].GetProperty("filePath").GetString()!.Replace('/', Path.DirectorySeparatorChar));
            var sec0Md = await File.ReadAllTextAsync(sec0Path);
            Assert.Contains("# Primary Hemostasis", sec0Md);
            Assert.Contains("## Figures", sec0Md);
            Assert.Contains(fig1ImgRel, sec0Md);

            Assert.Equal("Secondary Coagulation", sections[1].GetProperty("title").GetString());
            Assert.Equal(3, sections[1].GetProperty("pageStart").GetInt32());
            Assert.Equal(1, sections[1].GetProperty("figures").GetArrayLength());
        }

        // 2. --pattern pages --pages 2 --no-figures --quiet
        var pageC = new TestConsole();
        var pageExit = await CliApplicationRunner.ExecuteWithProviderAsync(
            ["pdf", "unpack", pdfPath, "--workspace", ws, "--pattern", "pages", "--pages", "2", "--no-figures", "--out-subdir", ".meloberry/sources/p2_only", "--quiet", "--json"],
            pageC, sp);
        Assert.True(pageExit == ExitCodes.Success, $"unpack pages failed: {pageC.StandardOutput}\n{pageC.StandardError}");
        using (var doc = JsonDocument.Parse(pageC.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            Assert.Equal("pages", data.GetProperty("pattern").GetString());
            Assert.Equal(1, data.GetProperty("sectionCount").GetInt32());
            Assert.Equal(0, data.GetProperty("figureCount").GetInt32());
            Assert.False(data.TryGetProperty("sections", out _), "Expected --quiet to omit sections array from stdout JSON.");
        }
        Assert.True(File.Exists(Path.Combine(ws, ".meloberry", "sources", "p2_only", "pages", "page_002.md")));

        // 3. --pattern single
        var singleC = new TestConsole();
        var singleExit = await CliApplicationRunner.ExecuteWithProviderAsync(
            ["pdf", "unpack", pdfPath, "--workspace", ws, "--pattern", "single", "--no-figures", "--out-subdir", ".meloberry/sources/single_doc", "--json"],
            singleC, sp);
        Assert.Equal(ExitCodes.Success, singleExit);
        Assert.True(File.Exists(Path.Combine(ws, ".meloberry", "sources", "single_doc", "document.md")));
    }

    [Fact]
    public async Task PdfTextAndExtract_AvoidRedundantBlobs_AndSupportHeadingsOnlyOutFileAndBoxesJson()
    {
        var ws = _fx.SubDir("pdf_text_extract_ws");
        var pdfPath = Path.Combine(ws, "ch1.pdf");
        await File.WriteAllTextAsync(pdfPath, "%PDF-1.4 fake");

        var fakePdf = new FakePdfExtractionPort(pdfPath);
        using var sp = BuildProviderWithFakePdf(fakePdf);

        // 1. Default pdf text --json emits markdown only (no duplicate blocks)
        var mdC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteWithProviderAsync(
            ["pdf", "text", pdfPath, "--workspace", ws, "--json"], mdC, sp));
        using (var doc = JsonDocument.Parse(mdC.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            Assert.Equal("markdown", data.GetProperty("format").GetString());
            Assert.True(data.TryGetProperty("markdown", out _));
            Assert.False(data.TryGetProperty("blocks", out _));
        }

        // 2. pdf text --format json emits blocks only (no duplicate markdown)
        var blocksC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteWithProviderAsync(
            ["pdf", "text", pdfPath, "--format", "json", "--workspace", ws, "--json"], blocksC, sp));
        using (var doc = JsonDocument.Parse(blocksC.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            Assert.Equal("json", data.GetProperty("format").GetString());
            Assert.False(data.TryGetProperty("markdown", out _));
            Assert.True(data.TryGetProperty("blocks", out var b) && b.GetArrayLength() > 0);
        }

        // 3. pdf text --headings-only was removed (folded into pdf outline --source headings)
        var removedHeadingsFlagC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteWithProviderAsync(
            ["pdf", "text", pdfPath, "--headings-only", "--workspace", ws, "--json"], removedHeadingsFlagC, sp));

        // 4. pdf text -o writes file and returns metadata without inline markdown/blocks
        var textOut = Path.Combine(ws, "extracted_text.md");
        var outC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteWithProviderAsync(
            ["pdf", "text", pdfPath, "-o", textOut, "--workspace", ws, "--json"], outC, sp));
        Assert.True(File.Exists(textOut));
        using (var doc = JsonDocument.Parse(outC.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            Assert.Equal(Path.GetFullPath(textOut), data.GetProperty("outputPath").GetString());
            Assert.False(data.TryGetProperty("markdown", out _));
            Assert.False(data.TryGetProperty("blocks", out _));
        }

        // 5. pdf extract --emit-boxes-json --for diagram-explore emits structured boxes + note stubs without duplicate changedAssets/masks
        var extC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteWithProviderAsync(
            ["pdf", "extract", pdfPath, "1.1", "--workspace", ws, "--emit-boxes-json", "--for", "diagram-explore", "--json"], extC, sp));
        using (var doc = JsonDocument.Parse(extC.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            Assert.False(data.TryGetProperty("changedAssets", out _), "changedAssets should be omitted unless --verbose.");
            var art = data.GetProperty("artifacts")[0];
            Assert.False(art.TryGetProperty("masks", out _), "raw masks should be omitted when --emit-boxes-json is active unless --verbose.");
            var box0 = art.GetProperty("boxes")[0];
            Assert.Equal("GpIb", box0.GetProperty("label").GetString());
            Assert.Equal(4, box0.GetProperty("rect").GetArrayLength());
            Assert.Contains("Describe GpIb", box0.GetProperty("note").GetString());
        }
    }

    [Fact]
    public async Task CompactJsonOutputs_TrimBloatByDefault_AndExpandOnVerbose()
    {
        var ws = _fx.SubDir("compact_ws");
        Directory.CreateDirectory(Path.Combine(ws, "content"));
        Directory.CreateDirectory(Path.Combine(ws, "assets"));
        await File.WriteAllTextAsync(Path.Combine(ws, "content", "intro.md"), "## Intro\n\nBody.");

        // 1. session save returns compact summary on --quiet and full details by default
        var sessionPath = Path.Combine(ws, "session.json");
        await File.WriteAllTextAsync(sessionPath, """
            {
              "schemaVersion": "0.0",
              "title": "Compact Test",
              "components": [
                { "kind": "article", "id": "art_1", "title": "Art", "specs": [{ "id": "s1", "topic": "text", "bodyFile": "content/intro.md" }] },
                { "kind": "quiz", "id": "quiz_1", "title": "Quiz", "specs": [{ "id": "m1", "topic": "mcq", "data": { "text": "Q?", "options": [{ "text": "A", "isCorrect": true }, { "text": "B", "isCorrect": false }] } }] }
              ]
            }
            """);

        var saveQuietC = new TestConsole();
        var saveExit = await CliApplicationRunner.ExecuteAsync(
            ["session", "save", sessionPath, "--quiet", "--json"], saveQuietC, _fx.AppDataDir);
        Assert.True(saveExit == ExitCodes.Success, $"session save --quiet failed: {saveQuietC.StandardOutput}\n{saveQuietC.StandardError}");
        string savedSessionId;
        using (var doc = JsonDocument.Parse(saveQuietC.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            savedSessionId = data.GetProperty("sessionId").GetString()!;
            Assert.Equal(2, data.GetProperty("componentCount").GetInt32());
        }

        // 2. check <sessionId> --readiness omits ready components by default; --verbose includes all
        var checkDefaultC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["check", savedSessionId, "--readiness", "--json"], checkDefaultC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(checkDefaultC.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            Assert.True(data.GetProperty("isReady").GetBoolean());
            Assert.Equal(0, data.GetProperty("incompleteComponents").GetArrayLength());
            Assert.False(data.TryGetProperty("components", out _));
        }

        var checkVerboseC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["check", savedSessionId, "--readiness", "--verbose", "--json"], checkVerboseC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(checkVerboseC.StandardOutput))
        {
            Assert.Equal(2, doc.RootElement.GetProperty("data").GetProperty("components").GetArrayLength());
        }

        // 5. preset list returns compact summary; preset show returns full components
        var presetListC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["preset", "list", "--json"], presetListC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(presetListC.StandardOutput))
        {
            var first = doc.RootElement.GetProperty("data").GetProperty("presets")[0];
            Assert.True(first.TryGetProperty("componentCount", out _));
            Assert.False(first.TryGetProperty("components", out _));
        }

        var presetShowC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["preset", "show", "session-standard-study", "--json"], presetShowC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(presetShowC.StandardOutput))
        {
            Assert.True(doc.RootElement.GetProperty("data").GetProperty("components").GetArrayLength() >= 2);
        }

        // 6. bare spec returns compact index; spec mcq returns full schema
        var bareSpecC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["spec", "--json"], bareSpecC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(bareSpecC.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            Assert.Equal("index", data.GetProperty("mode").GetString());
            Assert.True(data.GetProperty("topics").GetArrayLength() >= 19);
            Assert.False(data.TryGetProperty("schemas", out _));
        }

        // 7. review dashboard --quiet emits compact KPI summary
        var reviewQuietC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["review", "dashboard", "--quiet", "--json"], reviewQuietC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(reviewQuietC.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            Assert.Equal(0, data.GetProperty("kpis").GetProperty("dueTodayCount").GetInt32());
            Assert.False(data.TryGetProperty("weakCards", out _));
        }
    }

    [Fact]
    public void AgentsMd_IncludesUnpackLintGateAndSecondaryToolsWithoutDuplicatingWorkflow()
    {
        var live = AgentsMdRenderer.BuildLiveCliWorkflowSection(pdfRuntimeReady: true);
        var md = AgentsMdRenderer.Render(new AgentsMdRenderInput("mby", "0.5.0", ".", [live]), ContentSpecRegistry.Default);

        Assert.Contains("mby check ./session.json", md);
        Assert.Contains("mby session save ./session.json", md);
        Assert.Contains("mby pdf unpack", md);
        Assert.Contains("mby pdf text", md);
        Assert.Contains("--emit-boxes-json", md);
        Assert.Contains("CLI Commands", md);
        Assert.Contains("mby preset", md);
        Assert.Contains("mby review ingest", md);
        Assert.Contains("mby review --help --json", md);
        Assert.DoesNotContain("mby help", md);
        Assert.Contains("Destructive `preset apply`", md, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("mby layout ", md);
        Assert.DoesNotContain("mby draft ", md);
        Assert.DoesNotContain("mby media ", md);
        Assert.DoesNotContain("mby verify ", md);
    }

    [Fact]
    public async Task MediaVaultAndAssetHygieneHandlers_WorkEndToEndForStudio()
    {
        // Media management moved out of CLI into Studio; verify underlying Application handlers still work end-to-end
        var c1 = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["session", "create", "--subject", "Biology", "--topic", "Lab A", "--title", "Lib A", "--json"], c1, _fx.AppDataDir));
        string s1Id;
        string s1Dir;
        using (var doc = JsonDocument.Parse(c1.StandardOutput))
        {
            var d = doc.RootElement.GetProperty("data");
            s1Id = d.GetProperty("sessionId").GetString()!;
            s1Dir = d.GetProperty("storageDirectory").GetString()!;
        }

        var c2 = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["session", "create", "--subject", "Biology", "--topic", "Lab B", "--title", "Lib B", "--json"], c2, _fx.AppDataDir));
        string s2Id;
        using (var doc = JsonDocument.Parse(c2.StandardOutput))
            s2Id = doc.RootElement.GetProperty("data").GetProperty("sessionId").GetString()!;

        var imgPath = Path.Combine(_fx.SubDir("cli_media_src"), "diagram.png");
        await TestAssets.WritePngAsync(imgPath);

        using var sp = CliApplicationRunner.BuildServiceProvider(_fx.AppDataDir);
        using var scope = sp.CreateScope();
        var upload = scope.ServiceProvider.GetRequiredService<Meloberry.Application.Orchestration.UploadSessionAssetHandler>();
        var library = scope.ServiceProvider.GetRequiredService<GetMediaLibraryHandler>();
        var scan = scope.ServiceProvider.GetRequiredService<Meloberry.Application.Orchestration.ScanUnusedSessionAssetsHandler>();
        var prune = scope.ServiceProvider.GetRequiredService<Meloberry.Application.Orchestration.PruneUnusedSessionAssetsHandler>();
        var optimize = scope.ServiceProvider.GetRequiredService<OptimizeMediaImageHandler>();

        Assert.True((await upload.HandleAsync(new Meloberry.Application.Orchestration.UploadSessionAssetCommand(s1Id, imgPath))).IsSuccess);
        Assert.True((await upload.HandleAsync(new Meloberry.Application.Orchestration.UploadSessionAssetCommand(s2Id, imgPath))).IsSuccess);

        var lib = await library.HandleAsync(new GetMediaLibraryQuery(MediaKind: "image"));
        Assert.Equal(1, lib.UniqueAssetCount);
        Assert.Equal(2, lib.TotalReferenceCount);
        Assert.True(lib.SavedBytes > 0);

        var scanRes = await scan.HandleAsync(new Meloberry.Application.Orchestration.ScanUnusedSessionAssetsCommand(s1Id));
        Assert.True(scanRes.IsSuccess);
        Assert.True(scanRes.Value.UnusedAssetCount >= 1);

        var pruneRes = await prune.HandleAsync(new Meloberry.Application.Orchestration.PruneUnusedSessionAssetsCommand(s1Id));
        Assert.True(pruneRes.IsSuccess);
        Assert.True(pruneRes.Value.RemovedFileCount >= 1);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(s1Dir, "assets")));

        var optTarget = Path.Combine(_fx.SubDir("cli_opt_src"), "big.png");
        await TestAssets.WritePngAsync(optTarget);
        var optRes = await optimize.HandleAsync(new OptimizeMediaImageCommand(FilePath: optTarget, MaxDimensionPx: 256));
        Assert.True(optRes.IsSuccess);
        Assert.True(optRes.Value.WasModified);
        Assert.Equal(256, optRes.Value.OptimizedWidth);
    }

    private sealed class FakePdfExtractionPort(string pdfPath) : IPdfFigureExtractionPort
    {
        public bool IsAvailable => true;

        public Task<Result<PdfRuntimeStatusDto>> GetRuntimeStatusAsync(CancellationToken ct = default) =>
            Task.FromResult(Result<PdfRuntimeStatusDto>.Success(new PdfRuntimeStatusDto(
                IsInstalled: true,
                InstalledProvider: "cpu",
                ActiveInferenceEngine: "onnx-cpu",
                InstalledVersion: "1.0.0",
                RuntimeDirectory: Path.GetTempPath(),
                ActiveModelName: "doclayout_yolo",
                ActiveModelPath: "model.onnx",
                PretrainedModelInstalled: true,
                PretrainedModelPath: "model.onnx",
                TotalInstalledBytes: 1024)));

        public Task<Result<PdfRuntimeStatusDto>> EnsureRuntimeAsync(string provider, bool includeModel, Action<string>? onProgress, CancellationToken ct = default) =>
            GetRuntimeStatusAsync(ct);

        public Task<Result<PdfDocumentSummaryDto>> IngestPdfAsync(
            string path,
            string workspaceDirectory,
            double? confidenceOverride = null,
            bool refresh = false,
            Action<PdfProgressDto>? onProgress = null,
            CancellationToken ct = default)
        {
            var figs = new List<PdfDocumentFigureOutlineDto>
            {
                new(1, "Fig_20261224_000001_001", "1.1", 2, "diagram", "Figure 1.1", "Platelet \uFB01brin plug"),
                new(2, "Fig_20261224_000001_002", "1.2", 3, "figure", "Figure 1.2", "Intrinsic pathway")
            };

            return Task.FromResult(Result<PdfDocumentSummaryDto>.Success(new PdfDocumentSummaryDto(
                DocumentId: "Doc_20261224_000001_001",
                Title: "Hemostasis Chapter",
                WorkspaceDirectory: workspaceDirectory,
                StoredPdfPath: pdfPath,
                PageCount: 3,
                FigureCount: figs.Count,
                ModelName: "doclayout_yolo",
                ConfidenceThreshold: 0.25,
                InferenceEngine: "onnx-cpu",
                Figures: figs)));
        }

        public async Task<Result<IReadOnlyList<PdfExtractedFigureDto>>> ExtractFiguresAsync(
            PdfExtractRequest request,
            Action<PdfProgressDto>? onProgress = null,
            CancellationToken ct = default)
        {
            var outDir = request.OutputDirectory ?? Path.GetTempPath();
            Directory.CreateDirectory(outDir);

            var all = new List<(string Id, string Num, int Page, string Label, string Caption, string FileName)>
            {
                ("Fig_20261224_000001_001", "1.1", 2, "Figure 1.1", "Platelet \uFB01brin plug", "fig_1_1.png"),
                ("Fig_20261224_000001_002", "1.2", 3, "Figure 1.2", "Intrinsic pathway", "fig_1_2.png")
            };

            var selected = request.Selectors is { Count: > 0 } && !request.Selectors.Contains("all", StringComparer.OrdinalIgnoreCase)
                ? all.Where(a => request.Selectors.Any(s =>
                    s.Equals(a.Id, StringComparison.OrdinalIgnoreCase) ||
                    s.Equals(a.Num, StringComparison.OrdinalIgnoreCase) ||
                    s.Equals(a.Label, StringComparison.OrdinalIgnoreCase))).ToList()
                : all;

            var results = new List<PdfExtractedFigureDto>();
            foreach (var item in selected)
            {
                var imgPath = Path.Combine(outDir, item.FileName);
                await TestAssets.WritePngAsync(imgPath);

                var masks = new List<NormalizedMaskBoxDto>
                {
                    new(0, 0.1, 0.2, 0.25, 0.08, "GpIb", "solid")
                };

                if (request.IncludeMetadata)
                {
                    var metaPath = Path.ChangeExtension(imgPath, ".meta.json");
                    await File.WriteAllTextAsync(metaPath, """{"boxes":[{"label":"GpIb","rect":[0.1,0.2,0.25,0.08]}]}""", ct);
                }

                results.Add(new PdfExtractedFigureDto(
                    FigureId: item.Id,
                    PageNumber: item.Page,
                    ImagePath: imgPath,
                    PixelWidth: 800,
                    PixelHeight: 600,
                    Caption: item.Caption,
                    Label: item.Label,
                    FigureNumber: item.Num,
                    Masks: masks));
            }

            return Result<IReadOnlyList<PdfExtractedFigureDto>>.Success(results);
        }

        public Task<Result<IReadOnlyList<NormalizedMaskBoxDto>>> AutoMaskFigureAsync(string figureId, int paddingPx = 6, CancellationToken ct = default) =>
            Task.FromResult(Result<IReadOnlyList<NormalizedMaskBoxDto>>.Success([new(0, 0.1, 0.2, 0.25, 0.08, "GpIb", "solid")]));

        public Task<Result<PdfExtractedTextDto>> ExtractTextAsync(
            string target,
            string? pages = null,
            string format = "markdown",
            bool includeCaptions = false,
            string? headingQuery = null,
            int? headingLevel = null,
            bool includeTables = true,
            CancellationToken ct = default)
        {
            var blocks = new List<PdfTextBlockDto>
            {
                new(0, 1, "heading", 1, "Primary Hemostasis", 18, true, false),
                new(1, 1, "paragraph", null, "Endothelial injury exposes subendothelial collagen.", 11, false, false),
                new(2, 2, "paragraph", null, "Platelets adhere via GpIb and von Willebrand factor.", 11, false, false),
                new(3, 3, "heading", 1, "Secondary Coagulation", 18, true, false),
                new(4, 3, "paragraph", null, "Thrombin converts fibrinogen into cross-linked fibrin.", 11, false, false)
            };

            const string md = "# Primary Hemostasis\n\nEndothelial injury exposes subendothelial collagen.\n\nPlatelets adhere via GpIb and von Willebrand factor.\n\n# Secondary Coagulation\n\nThrombin converts fibrinogen into cross-linked fibrin.\n";

            return Task.FromResult(Result<PdfExtractedTextDto>.Success(new PdfExtractedTextDto(
                DocumentId: "Doc_20261224_000001_001",
                SourcePdfPath: pdfPath,
                PageCount: 3,
                Format: format,
                BlockCount: blocks.Count,
                HeadingCount: 2,
                ParagraphCount: 3,
                FromCache: false,
                Markdown: md,
                Blocks: blocks)));
        }
    }
}
