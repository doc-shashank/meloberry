using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Meloberry.Application.Pdf.Configuration;
using Meloberry.Application.Pdf.Documents;
using Meloberry.Cli.Abstractions;
using Meloberry.Cli.Hosting;
using Meloberry.Domain.Pdf.Documents;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.CliTests.Pdf;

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
