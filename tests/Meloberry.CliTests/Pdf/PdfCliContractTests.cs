using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Meloberry.Cli.Abstractions;
using Meloberry.Cli.Hosting;
using Meloberry.TestSupport;
using Xunit;

namespace Meloberry.CliTests.Pdf;

public sealed class PdfCliContractTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_cli_pdf_native");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task MbyPdf_StatusConfigModelCacheAndUninstall_WorkEndToEnd()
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

        // 2. mby pdf config get / set / reset
        var cCfgGet = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["pdf", "config", "get", "--json"], cCfgGet, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(cCfgGet.StandardOutput))
        {
            Assert.Equal(150, doc.RootElement.GetProperty("data").GetProperty("dpi").GetInt32());
        }

        var cCfgSet = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["pdf", "config", "set", "--dpi", "240", "--format", "jpg", "--mask-style", "blur", "--preserve-vectors", "--extract-contour", "--include-metadata", "--no-auto-install", "--json"],
            cCfgSet, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(cCfgSet.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            Assert.Equal(240, data.GetProperty("dpi").GetInt32());
            Assert.Equal("jpg", data.GetProperty("format").GetString());
            Assert.Equal("blur", data.GetProperty("maskStyle").GetString());
            Assert.True(data.GetProperty("preserveVectors").GetBoolean());
            Assert.True(data.GetProperty("extractContour").GetBoolean());
            Assert.True(data.GetProperty("includeMetadata").GetBoolean());
            Assert.False(data.GetProperty("autoInstallRuntime").GetBoolean());
        }

        // Toggle booleans back off cleanly via --no-* flags
        var cCfgUnset = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["pdf", "config", "set", "--no-preserve-vectors", "--no-extract-contour", "--no-include-metadata", "--auto-install", "--json"],
            cCfgUnset, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(cCfgUnset.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            Assert.False(data.GetProperty("preserveVectors").GetBoolean());
            Assert.False(data.GetProperty("extractContour").GetBoolean());
            Assert.False(data.GetProperty("includeMetadata").GetBoolean());
            Assert.True(data.GetProperty("autoInstallRuntime").GetBoolean());
        }

        // Conflicting positive & negative flags must fail validation
        var cCfgConflict = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["pdf", "config", "set", "--preserve-vectors", "--no-preserve-vectors", "--json"],
            cCfgConflict, _fx.AppDataDir));

        var cCfgReset = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["pdf", "config", "reset", "--json"], cCfgReset, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(cCfgReset.StandardOutput))
        {
            Assert.Equal(150, doc.RootElement.GetProperty("data").GetProperty("dpi").GetInt32());
            Assert.Equal("png", doc.RootElement.GetProperty("data").GetProperty("format").GetString());
        }

        // 3. mby pdf model info / threshold / reset
        var cModelInfo = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["pdf", "model", "info", "--json"], cModelInfo, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(cModelInfo.StandardOutput))
        {
            Assert.True(doc.RootElement.GetProperty("success").GetBoolean());
            Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("data").GetProperty("modelName").GetString()));
        }

        var cModelThresh = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["pdf", "model", "threshold", "0.42", "--iou", "0.55", "--json"], cModelThresh, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(cModelThresh.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            Assert.Equal(0.42, data.GetProperty("confidenceThreshold").GetDouble(), 2);
            Assert.Equal(0.55, data.GetProperty("iouThreshold").GetDouble(), 2);
        }

        var cModelReset = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["pdf", "model", "reset", "--json"], cModelReset, _fx.AppDataDir));
        Assert.True(JsonDocument.Parse(cModelReset.StandardOutput).RootElement.GetProperty("success").GetBoolean());

        // 4. mby pdf cache status / clear
        var cCacheStatus = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["pdf", "cache", "status", "--json"], cCacheStatus, _fx.AppDataDir));
        Assert.True(JsonDocument.Parse(cCacheStatus.StandardOutput).RootElement.GetProperty("success").GetBoolean());

        var cCacheClear = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["pdf", "cache", "clear", "--json"], cCacheClear, _fx.AppDataDir));
        Assert.True(JsonDocument.Parse(cCacheClear.StandardOutput).RootElement.GetProperty("success").GetBoolean());

        // 5. mby pdf runtime uninstall --keep-model --json (succeeds cleanly even when nothing is installed)
        var cUninstall = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["pdf", "runtime", "uninstall", "--keep-model", "--json"], cUninstall, _fx.AppDataDir));
        Assert.True(JsonDocument.Parse(cUninstall.StandardOutput).RootElement.GetProperty("success").GetBoolean());
    }

    [Fact]
    public async Task MbyPdf_IndexRenderLsGetAddPatchMasksExtractTextUnpackAndRm_FullWorkflow()
    {
        var prevOffline = Environment.GetEnvironmentVariable("MBY_OFFLINE");
        Environment.SetEnvironmentVariable("MBY_OFFLINE", "1");
        try
        {
        var ws = _fx.SubDir("pdf_ws");
        var pdfPath = Path.Combine(ws, "sample_chapter.pdf");
        await File.WriteAllBytesAsync(pdfPath, BuildSamplePdfBytes());

        // 1. mby pdf index
        var cIndex = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["pdf", "index", pdfPath, "--workspace", ws, "--json"], cIndex, _fx.AppDataDir));
        string docId;
        using (var doc = JsonDocument.Parse(cIndex.StandardOutput))
        {
            Assert.True(doc.RootElement.GetProperty("success").GetBoolean(), cIndex.StandardOutput);
            var data = doc.RootElement.GetProperty("data");
            docId = data.GetProperty("documentId").GetString()!;
            Assert.StartsWith("Doc_", docId, StringComparison.Ordinal);
            Assert.Equal(1, data.GetProperty("pageCount").GetInt32());
        }

        // 2. mby pdf ls
        var cLs = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["pdf", "ls", "--json"], cLs, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(cLs.StandardOutput))
        {
            Assert.True(doc.RootElement.GetProperty("data").GetProperty("count").GetInt32() >= 1);
        }

        // 3. mby pdf get <docId> --view full
        var cGet = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["pdf", "get", docId, "--view", "full", "--json"], cGet, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(cGet.StandardOutput))
        {
            Assert.Equal(docId, doc.RootElement.GetProperty("data").GetProperty("documentId").GetString());
        }

        // 4. mby pdf render <docId> & relative path with --workspace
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

        // 4b. mby pdf check <docId>
        var cCheck = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["pdf", "check", docId, "--json"], cCheck, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(cCheck.StandardOutput))
        {
            Assert.True(doc.RootElement.GetProperty("success").GetBoolean());
            Assert.Equal(docId, doc.RootElement.GetProperty("data").GetProperty("targetId").GetString());
            Assert.Equal(0, doc.RootElement.GetProperty("data").GetProperty("errorCount").GetInt32());
        }

        // 5. mby pdf add <docId> --page 1 --box 70,490,240,180 --category diagram --number 2.9 --caption "Custom Diagram"
        var cAdd = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["pdf", "add", docId, "--page", "1", "--box", "70,490,240,180", "--category", "diagram", "--number", "2.9", "--caption", "Custom Diagram", "--json"],
            cAdd, _fx.AppDataDir));
        string figId;
        using (var doc = JsonDocument.Parse(cAdd.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            figId = data.GetProperty("figureId").GetString()!;
            Assert.StartsWith("Fig_", figId, StringComparison.Ordinal);
            Assert.Equal("diagram", data.GetProperty("category").GetString());
        }

        // 6. mby pdf patch <figId> --box 75,495,235,175 --caption "Updated Diagram"
        var cPatch = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["pdf", "patch", figId, "--box", "75,495,235,175", "--caption", "Updated Diagram", "--json"],
            cPatch, _fx.AppDataDir));
        Assert.True(JsonDocument.Parse(cPatch.StandardOutput).RootElement.GetProperty("success").GetBoolean());

        // 7. mby pdf masks add|list|rm|clear <figId>
        var cMaskRect = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["pdf", "masks", "add", figId, "--rect", "105,570,95,20", "--label", "Encoder Block", "--style", "solid", "--color", "#1E293B", "--json"],
            cMaskRect, _fx.AppDataDir));
        Assert.Equal(1, JsonDocument.Parse(cMaskRect.StandardOutput).RootElement.GetProperty("data").GetProperty("totalMasks").GetInt32());

        var cMaskPoly = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["pdf", "masks", "add", figId, "--poly", "100,520;180,520;180,550;100,550", "--label", "Polygon Region", "--style", "blur", "--json"],
            cMaskPoly, _fx.AppDataDir));
        Assert.Equal(2, JsonDocument.Parse(cMaskPoly.StandardOutput).RootElement.GetProperty("data").GetProperty("totalMasks").GetInt32());

        var cMaskList = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["pdf", "masks", "list", figId, "--json"], cMaskList, _fx.AppDataDir));
        Assert.Equal(2, JsonDocument.Parse(cMaskList.StandardOutput).RootElement.GetProperty("data").GetProperty("savedMasks").GetArrayLength());

        // 8. mby pdf extract <docId> <figId> --workspace <ws> --padding 4 --emit-boxes-json --for relabel (unmasked + boxes)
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

        // Remove mask #2, then clear
        var cMaskRm = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["pdf", "masks", "rm", figId, "2", "--json"], cMaskRm, _fx.AppDataDir));
        Assert.Equal(1, JsonDocument.Parse(cMaskRm.StandardOutput).RootElement.GetProperty("data").GetProperty("remainingMasks").GetInt32());

        var cMaskClear = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["pdf", "masks", "clear", figId, "--json"], cMaskClear, _fx.AppDataDir));
        Assert.Equal(1, JsonDocument.Parse(cMaskClear.StandardOutput).RootElement.GetProperty("data").GetProperty("clearedCount").GetInt32());

        // 9. mby pdf text, outline, apply-spec, resolve-citation & unpack
        var cOutline = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["pdf", "outline", docId, "--json"], cOutline, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(cOutline.StandardOutput))
        {
            Assert.Equal(docId, doc.RootElement.GetProperty("data").GetProperty("documentId").GetString());
            Assert.True(doc.RootElement.GetProperty("data").GetProperty("nodes").GetArrayLength() >= 1);
        }

        var cApply = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["pdf", "apply-spec", figId, "--topic", "image", "--workspace", ws, "--json"], cApply, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(cApply.StandardOutput))
        {
            Assert.Equal("image", doc.RootElement.GetProperty("data").GetProperty("specTopic").GetString());
        }

        var cCite = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["pdf", "resolve-citation", "--page", "1", "--doc", docId, "--figure", figId, "--json"], cCite, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(cCite.StandardOutput))
        {
            Assert.True(doc.RootElement.GetProperty("data").GetProperty("existsInIndex").GetBoolean());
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

        // 10. mby pdf rm <figId> & mby pdf rm <docId>
        var cRmFig = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["pdf", "rm", figId, "--json"], cRmFig, _fx.AppDataDir));
        Assert.Equal(figId, JsonDocument.Parse(cRmFig.StandardOutput).RootElement.GetProperty("data").GetProperty("deletedId").GetString());

        var cRmDoc = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["pdf", "rm", docId, "--json"], cRmDoc, _fx.AppDataDir));
        Assert.Equal(docId, JsonDocument.Parse(cRmDoc.StandardOutput).RootElement.GetProperty("data").GetProperty("deletedId").GetString());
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
